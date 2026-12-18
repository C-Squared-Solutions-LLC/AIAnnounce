using System;
using System.Collections.Generic;
using System.Linq;

namespace AIAnnounce;

// What each session costs the machine: CPU and private memory of its whole process tree (the CLI,
// its MCP servers, the shells and commands its tools started). Fed by the monitor's process scans;
// CPU is the CPU time used between two scans, as a share of every core, like Task Manager shows it.
sealed class ResourceMeter
{
    Dictionary<int, ProcEntry> procs = new();
    Dictionary<int, List<ProcEntry>> children = new();
    DateTime scannedAt;
    bool fresh;
    readonly Dictionary<int, (long Cpu, DateTime At)> last = new();
    readonly Dictionary<int, SessionUsage> usage = new();
    readonly int cores = Math.Max(1, Environment.ProcessorCount);

    public void Scan(Dictionary<int, ProcEntry> procs, Dictionary<int, List<ProcEntry>> children, DateTime now)
    {
        this.procs = procs;
        this.children = children;
        scannedAt = now;
        fresh = true;
    }

    // Sets Usage on each view; the numbers change only when a new scan came in.
    public void Apply(IReadOnlyList<SessionView> views)
    {
        if (fresh)
        {
            fresh = false;
            usage.Clear();
            foreach (var v in views)
            {
                if (!procs.TryGetValue(v.Pid, out var root)) continue;
                var tree = Tree(Root(root, v.Source)).ToList();
                long cpu = tree.Sum(p => p.CpuTicks);
                double? percent = null;
                if (last.TryGetValue(v.Pid, out var before) && scannedAt > before.At)
                {
                    // a child that exited took its CPU time with it: never below zero
                    long used = Math.Max(0, cpu - before.Cpu);
                    percent = Math.Min(100, used * 100.0 / ((scannedAt - before.At).Ticks * (double)cores));
                }
                last[v.Pid] = (cpu, scannedAt);
                usage[v.Pid] = new SessionUsage(percent, tree.Sum(p => p.PrivateBytes), tree.Count);
            }
            var live = views.Select(v => v.Pid).ToHashSet();
            foreach (int gone in last.Keys.Where(k => !live.Contains(k)).ToList()) last.Remove(gone);
        }
        foreach (var v in views) v.Usage = usage.GetValueOrDefault(v.Pid);
    }

    // Codex runs under a node.exe wrapper that exists only for it; count that too.
    ProcEntry Root(ProcEntry p, Cli source) =>
        source == Cli.Codex && procs.TryGetValue(p.ParentPid, out var parent) && parent.Exe.Equals("node.exe", StringComparison.OrdinalIgnoreCase)
            && children.TryGetValue(parent.Pid, out var kids) && kids.Count == 1 ? parent : p;

    // The process and everything below it. A pid can be reused by a process whose "parent" exited
    // long ago, so each pid is visited once.
    IEnumerable<ProcEntry> Tree(ProcEntry root)
    {
        var seen = new HashSet<int> { root.Pid };
        var queue = new Queue<ProcEntry>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            yield return p;
            if (children.TryGetValue(p.Pid, out var kids))
                foreach (var k in kids)
                    if (k.Pid != 0 && seen.Add(k.Pid)) queue.Enqueue(k);
        }
    }

    public static string Format(SessionUsage u) =>
        (u.CpuPercent is double c ? $"{(c >= 10 ? c.ToString("0") : c.ToString("0.0"))}% CPU · " : "") + Bytes(u.MemoryBytes);

    public static string Bytes(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, b >> 20)} MB";
}
