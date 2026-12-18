package com.csquaredsolutions.aiannounce

import com.csquaredsolutions.aiannounce.net.Remote
import com.csquaredsolutions.aiannounce.widget.StatusWidget
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

class ModelTest {
    // The shape OverlayForm.RemoteState sends, trimmed to one session.
    private val state = """
        {"version":"1.5.0","pcName":"DESK","pausedCount":0,"pauseChanging":false,"pauseError":null,
         "sessions":[{"key":{"pid":42,"procStart":133,"id":"abc"},"source":"Claude","product":"Claude Code","title":"api","project":"server",
           "cwd":"D:\\server","state":"Waiting","statusText":"Needs permission","since":"2026-12-17T10:00:00.1234567Z","attention":"Bash: ls",
           "attentionKind":"permission","attentionKey":"k1","activity":null,"alert":true,"paused":false,"pauseLabel":null,"pauseError":null,
           "takesPrompt":false,"backgroundOnly":false,"canRestart":false,"restarting":false,"version":"2.1","latestVersion":null,"hasChat":true,
           "items":[{"kind":"Agent","label":"Explore","detail":null,"activity":null,"started":null}]}],
         "usage":[{"provider":"Claude","name":"Claude","plan":"Max","live":true,"message":null,"limits":[
           {"label":"Week","percent":73.5,"available":true,"warning":true,"critical":false,"resetsAt":"2026-12-20T00:00:00+00:00","pauseAt":90},
           {"label":"Session","percent":10,"available":true,"warning":false,"critical":false,"resetsAt":null,"pauseAt":null}]}],
         "limitHits":[],"settings":{"notifications":true,"sound":false,"finishedNotify":true,"finishedSound":true,"planUsage":true,
           "hideIdle":false,"collapsed":false,"overlayVisible":true,"claudeFeed":true,"pauseAt":{},"pauseChoices":[80,90]},
         "logins":[{"id":"a","email":"a@example.com","name":null,"org":null,"plan":"max","active":true,"expired":false}]}
    """.trimIndent()

    @Test fun parsesState() {
        val s = PcState.parse(JSONObject(state))
        assertEquals("DESK", s.pcName)
        val session = s.sessions.single()
        assertEquals(SessionKey(42, 133, "abc"), session.key)
        assertTrue(session.alert && session.waiting)
        assertEquals("permission", session.attentionKind)
        assertNotNull(session.since)
        assertNull(session.activity)
        assertEquals(90, s.usage[0].limits[0].pauseAt)
        assertNull(s.usage[0].limits[1].pauseAt)
        assertEquals(Instant.parse("2026-12-20T00:00:00Z"), s.usage[0].limits[0].resetsAt)
        assertEquals(listOf(80, 90), s.settings.pauseChoices)
        assertFalse(s.settings.sound)
        assertEquals("a@example.com", s.logins[0].title)
        assertEquals(1, s.alerts.size)
    }

    @Test fun sessionKeysRoundTrip() {
        val k = SessionKey(7, 99, "id:with:colons")
        assertEquals(k, SessionKey.parse(k.tag))
        assertNull(SessionKey.parse("garbage"))
        assertNull(SessionKey.from(JSONObject("{\"pid\":0,\"procStart\":1,\"id\":\"x\"}")))
    }

    @Test fun parsesDotNetTimes() {
        assertNotNull(parseInstant("2026-12-17T10:00:00.1234567Z"))
        assertNotNull(parseInstant("2026-12-17T10:00:00.1234567"))
        assertNotNull(parseInstant("2026-12-17T10:00:00.1234567-07:00"))
    }

    @Test fun hostsAreValidated() {
        assertTrue(PairingInfo.validHost("100.64.1.2"))
        assertTrue(PairingInfo.validHost("desk.tail1234.ts.net"))
        assertFalse(PairingInfo.validHost("evil.com/path"))
        assertFalse(PairingInfo.validHost("user@host"))
        assertFalse(PairingInfo.validHost(""))
    }

    @Test fun pairingJsonIsChecked() {
        val pin = "A".repeat(43) + "="
        val good = JSONObject().put("v", 1).put("pc", "DESK").put("hosts", org.json.JSONArray(listOf("100.64.0.1", "bad/host")))
            .put("port", 47823).put("pin", pin).put("code", "x".repeat(24))
        val info = PairingInfo.fromJson(good)!!
        assertEquals(listOf("100.64.0.1"), info.hosts)
        assertNull(PairingInfo.fromJson(JSONObject(good.toString()).put("v", 2)))
        assertNull(PairingInfo.fromJson(JSONObject(good.toString()).put("pin", "short")))
        assertNull(PairingInfo.fromJson(JSONObject(good.toString()).put("port", 70000)))
    }

    @Test fun widgetSummarizes() {
        val s = PcState.parse(JSONObject(state))
        val c = StatusWidget.Content.of(s, Remote.Status.Connected, "DESK")
        assertTrue(c.headline, c.headline.contains("1 needs you"))
        assertTrue(c.detail, c.detail.startsWith("api: Bash: ls"))
        assertTrue(c.usage, c.usage.contains("Week 73%"))
        assertEquals(s.sessions[0].key.tag, c.alertTag)
        val offline = StatusWidget.Content.of(s, Remote.Status.Offline, "DESK")
        assertTrue(offline.status.contains("last known"))
        assertEquals("Open to pair", StatusWidget.Content.of(null, Remote.Status.Unpaired, null).headline)
    }

    @Test fun pastSessions() {
        val list = PastSession.parseAll(JSONObject("""
            {"sessions":[
              {"cli":"claude","product":"Claude","id":"abc-1","title":"Release Helper","prompt":"tidy it","project":"alpha",
               "lastActive":"2026-12-01T10:00:00.0000000Z","running":true,"key":{"pid":42,"procStart":7,"id":"abc-1"}},
              {"cli":"codex","product":"Codex","id":"def-2","title":"Migration","prompt":null,"project":"beta","lastActive":"2026-11-30T09:00:00Z","running":false,"key":null}
            ]}"""))
        assertEquals(2, list.size)
        assertEquals(SessionKey(42, 7, "abc-1"), list[0].key)
        assertTrue(list[0].running)
        assertEquals(null, list[1].prompt)
        assertEquals(null, list[1].key)
        assertEquals("beta", list[1].project)
        val p = Projects.parse(JSONObject("""{"root":"D:\\Work","folders":[{"name":"alpha"},{"name":""},{"name":"beta"}]}"""))
        assertEquals("D:\\Work", p.root)
        assertEquals(listOf("alpha", "beta"), p.folders)
    }
}
