using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace AIAnnounce.Remote;

// A request the phone can't have: shown to it as the reason.
sealed class RemoteRefusal(string message) : Exception(message);

// One end of the hub: a paired phone over its WebSocket, or the PC's own chat window.
abstract class HubClient(RemoteDevices.Device device)
{
    public RemoteDevices.Device Device { get; } = device;
    public bool Quiet { get; set; }  // the phone is in the background: skip the machine stats
    public virtual bool IsPhone => true;
    public abstract void Send(string json);
    public abstract void Close();
}

// What every connected phone sees: the overlay's state as one message (sent only when it changes),
// machine load every few seconds, and events. Requests come back through HandleAsync.
sealed class RemoteHub
{
    readonly List<HubClient> clients = new();
    string? state, machine;

    static readonly JsonElement NoArgs = JsonDocument.Parse("{}").RootElement.Clone();

    public MediaStore Media { get; } = new();
    public Func<SessionKey, SessionView?>? FindSession { get; set; }
    // Everything that changes the PC runs on the overlay's thread; set by the overlay.
    public Func<HubClient, string, JsonElement, Task<JsonNode?>>? Actions { get; set; }
    public event Action? ClientsChanged;

    // phones only: the PC's own chat window isn't a connection to report
    public int Count { get { lock (clients) return clients.Count(c => c.IsPhone); } }
    public bool HasClients { get { lock (clients) return clients.Count > 0; } }
    public IReadOnlyList<string> Connected { get { lock (clients) return clients.Where(c => c.IsPhone).Select(c => c.Device.Name).ToList(); } }

    public void Add(HubClient client)
    {
        lock (clients) clients.Add(client);
        client.Send(new JsonObject
        {
            ["t"] = "hello", ["version"] = AppVersion.Current, ["pcName"] = Environment.MachineName,
            ["device"] = new JsonObject { ["id"] = client.Device.Id, ["name"] = client.Device.Name },
        }.ToJsonString());
        if (state != null) client.Send(state);
        if (machine != null) client.Send(machine);
        if (client.IsPhone) Log.Write($"remote: {client.Device.Name} connected");
        ClientsChanged?.Invoke();
    }

    public void Remove(HubClient client)
    {
        lock (clients) clients.Remove(client);
        if (client.IsPhone) Log.Write($"remote: {client.Device.Name} disconnected");
        ClientsChanged?.Invoke();
    }

    // when phone access goes off: the chat window stays
    public void CloseAll()
    {
        lock (clients) foreach (var c in clients.Where(c => c.IsPhone)) c.Close();
    }

    // Drops a removed phone's live connection right away.
    public void Disconnect(string deviceId)
    {
        lock (clients) foreach (var c in clients.Where(c => c.Device.Id == deviceId)) c.Close();
    }

    public void PublishState(JsonObject value)
    {
        string json = new JsonObject { ["t"] = "state", ["state"] = value }.ToJsonString();
        if (json == state) return;
        state = json;
        Broadcast(json, _ => true);
    }

    public void PublishMachine(JsonObject value)
    {
        machine = new JsonObject { ["t"] = "machine", ["machine"] = value }.ToJsonString();
        Broadcast(machine, c => !c.Quiet);
    }

    public void PublishEvent(JsonObject value) =>
        Broadcast(new JsonObject { ["t"] = "event", ["event"] = value }.ToJsonString(), _ => true);

    void Broadcast(string json, Func<HubClient, bool> to)
    {
        lock (clients) foreach (var c in clients.Where(to)) c.Send(json);
    }

    public async Task HandleAsync(HubClient client, string text)
    {
        long id = 0;
        JsonNode? data = null;
        string? error = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            id = Json.Long(root, "id");
            string action = Json.Str(root, "action") ?? "";
            var given = Json.Get(root, "args");
            var args = given.ValueKind == JsonValueKind.Object ? given.Clone() : NoArgs;
            switch (action)
            {
                case "ping":
                    data = new JsonObject { ["at"] = DateTime.UtcNow.ToString("o") };
                    break;
                case "quiet":
                    client.Quiet = Json.Bool(args, "on");
                    if (!client.Quiet && machine != null) client.Send(machine);
                    break;
                case "state":
                    if (state != null) client.Send(state);
                    break;
                case "chat":
                    var session = Session(args);
                    long before = Json.Long(args, "before");
                    data = await Task.Run(() => ChatReader.Page(session, before > 0 ? before : null, Media));
                    break;
                default:
                    if (Actions == null) throw new RemoteRefusal("The PC isn't ready yet.");
                    data = await Actions(client, action, args);
                    break;
            }
        }
        catch (RemoteRefusal ex) { error = ex.Message; }
        catch (JsonException) { error = "Malformed request."; }
        catch (Exception ex)
        {
            Log.Write("remote request: " + ex.GetType().Name + " " + ex.Message);
            error = "The PC hit an error: " + ex.GetType().Name;
        }
        var reply = new JsonObject { ["t"] = "reply", ["id"] = id, ["ok"] = error == null };
        if (error != null) reply["error"] = error;
        else if (data != null) reply["data"] = data;
        client.Send(reply.ToJsonString());
    }

    public SessionView Session(JsonElement args) =>
        SessionKey.From(args) is { } key && FindSession?.Invoke(key) is { } s ? s : throw new RemoteRefusal("That session has ended or changed.");
}

// Which session a request means: the same pid, process start and conversation the phone was shown,
// so a recycled pid or a terminal that switched conversations is never typed into.
readonly record struct SessionKey(int Pid, long ProcStart, string SessionId)
{
    public static SessionKey? From(JsonElement args)
    {
        var s = Json.Get(args, "session");
        if (s.ValueKind != JsonValueKind.Object) return null;
        int pid = (int)Json.Long(s, "pid");
        long start = Json.Long(s, "procStart");
        string? id = Json.Str(s, "id");
        return pid > 0 && start > 0 && id != null ? new SessionKey(pid, start, id) : null;
    }

    public bool Matches(SessionView v) => v.Pid == Pid && v.ProcStart == ProcStart && v.SessionId == SessionId;
}
