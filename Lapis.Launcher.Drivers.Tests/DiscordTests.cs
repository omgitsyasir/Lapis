using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lapis.Launcher.Core.Presence;
using Lapis.Launcher.Drivers.Discord;
using Shouldly;

namespace Lapis.Launcher.Drivers.Tests;

/// <summary>A Discord that exists only in memory: answers the handshake, records commands, and can pass away.</summary>
internal sealed class FakeDiscord : IDiscordTransport
{
    private readonly object _lock = new();
    private PipeStream? _server;

    public bool Running { get; set; } = true;
    public bool Ready { get; set; } = true;
    public int Connections { get; private set; }
    public List<JsonObject> Handshakes { get; } = [];
    public List<JsonObject> Commands { get; } = [];
    public List<(DiscordOpcode, string)> Raw { get; } = [];

    public async Task<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!Running)
            return null;

        return await ConnectDuplexAsync();
    }

    private Task<Stream?> ConnectDuplexAsync()
    {
        var (client, server) = DuplexStream.Pair();
        lock (_lock)
        {
            Connections++;
            _serverSide = server;
        }

        _ = Task.Run(() => ServeAsync(server));
        return Task.FromResult<Stream?>(client);
    }

    private Stream? _serverSide;

    private async Task ServeAsync(Stream server)
    {
        try
        {
            while (await DiscordFraming.ReadAsync(server, CancellationToken.None) is { } frame)
            {
                lock (_lock)
                    Raw.Add(frame);

                var json = JsonNode.Parse(frame.Json)!.AsObject();

                if (frame.Opcode == DiscordOpcode.Handshake)
                {
                    lock (_lock)
                        Handshakes.Add(json);

                    if (Ready)
                        await server.WriteAsync(DiscordFraming.Encode(DiscordOpcode.Frame, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1}}"""));
                }
                else if (frame.Opcode == DiscordOpcode.Frame)
                {
                    lock (_lock)
                        Commands.Add(json);
                }
            }
        }
        catch (Exception)
        {
            // Closed
        }
    }

    public Task SendAsync(DiscordOpcode opcode, string json) => _serverSide!.WriteAsync(DiscordFraming.Encode(opcode, json)).AsTask();

    /// <summary>Discord quits: its end of the connection closes.</summary>
    public void Quit()
    {
        Running = false;
        _serverSide?.Dispose();
    }

    public int Count(Func<JsonObject, bool> match)
    {
        lock (_lock)
            return Commands.Count(match);
    }
}

/// <summary>Two connected in-memory streams.</summary>
internal sealed class DuplexStream : Stream
{
    private readonly Stream _read;
    private readonly Stream _write;

    private DuplexStream(Stream read, Stream write) => (_read, _write) = (read, write);

    public static (Stream A, Stream B) Pair()
    {
        var ab = new AnonymousPipeServerStream(PipeDirection.Out);
        var abRead = new AnonymousPipeClientStream(PipeDirection.In, ab.ClientSafePipeHandle);
        var ba = new AnonymousPipeServerStream(PipeDirection.Out);
        var baRead = new AnonymousPipeClientStream(PipeDirection.In, ba.ClientSafePipeHandle);
        return (new DuplexStream(baRead, ab), new DuplexStream(abRead, ba));
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _write.Flush();
    public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, count);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _read.ReadAsync(buffer, offset, count, ct);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _read.ReadAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => _write.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _write.WriteAsync(buffer, ct);
    public override Task FlushAsync(CancellationToken ct) => _write.FlushAsync(ct);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _read.Dispose();
            _write.Dispose();
        }

        base.Dispose(disposing);
    }
}

public class DiscordTests
{
    private static readonly Guid Game = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTime Started = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DiscordOptions Options(string id = "12345") => new() { ClientId = id, ReconnectInterval = TimeSpan.FromMilliseconds(30), HandshakeTimeout = TimeSpan.FromSeconds(2) };

    private static PresenceState State(string? details = "In a match", string? state = "Round 3", int? size = 2, int? max = 4, int? pid = 4242)
        => new(Game, "Spacewar", Started, details, state, size, max, ProcessId: pid);

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(15);

        condition().ShouldBeTrue("the condition did not become true in time");
    }

    private static bool IsSet(JsonObject c) => c["cmd"]?.GetValue<string>() == "SET_ACTIVITY";

    // ----- Framing and paths -----

    [Fact]
    public async Task Frames_are_little_endian_opcode_then_length_then_utf8_json()
    {
        var bytes = DiscordFraming.Encode(DiscordOpcode.Frame, """{"é":1}""");

        bytes[0].ShouldBe((byte)1);
        BitConverter.ToInt32(bytes, 4).ShouldBe(bytes.Length - 8);

        using var stream = new MemoryStream(bytes);
        var frame = await DiscordFraming.ReadAsync(stream, CancellationToken.None);
        frame!.Value.Opcode.ShouldBe(DiscordOpcode.Frame);
        frame.Value.Json.ShouldBe("""{"é":1}""");
        (await DiscordFraming.ReadAsync(stream, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task An_oversized_frame_is_refused()
    {
        var header = new byte[8];
        BitConverter.GetBytes(1).CopyTo(header, 0);
        BitConverter.GetBytes(DiscordFraming.MaxPayload + 1).CopyTo(header, 4);

        await Should.ThrowAsync<InvalidDataException>(() => DiscordFraming.ReadAsync(new MemoryStream(header), CancellationToken.None));
    }

    [Fact]
    public async Task A_truncated_frame_is_the_end_of_the_stream()
    {
        var bytes = DiscordFraming.Encode(DiscordOpcode.Frame, "{}");

        (await DiscordFraming.ReadAsync(new MemoryStream(bytes[..^1]), CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public void Windows_pipes_are_slots_zero_to_nine()
    {
        var paths = DiscordIpcPaths.Windows().ToList();

        paths.Count.ShouldBe(10);
        paths[0].ShouldBe(@"\\.\pipe\discord-ipc-0");
        paths[9].ShouldBe(@"\\.\pipe\discord-ipc-9");
    }

    [Fact]
    public void Unix_sockets_cover_the_runtime_dirs_flatpak_and_snap_lowest_slot_first()
    {
        var env = new Dictionary<string, string> { ["XDG_RUNTIME_DIR"] = "/run/user/1000/", ["TMPDIR"] = "/var/tmp" };
        var paths = DiscordIpcPaths.Unix(k => env.GetValueOrDefault(k)).ToList();

        paths[0].ShouldBe("/run/user/1000/discord-ipc-0");
        paths[1].ShouldBe("/run/user/1000/discord-ipc-1");
        paths.ShouldContain("/run/user/1000/app/com.discordapp.Discord/discord-ipc-0");
        paths.ShouldContain("/run/user/1000/snap.discord/discord-ipc-3");
        paths.ShouldContain("/var/tmp/discord-ipc-9");
        paths.ShouldContain("/tmp/discord-ipc-0");
        paths.Distinct().Count().ShouldBe(paths.Count);
        paths.Count.ShouldBe(3 * 5 * 10);
    }

    [Fact]
    public void An_unset_runtime_dir_is_skipped_and_tmp_is_not_repeated()
    {
        var paths = DiscordIpcPaths.Unix(k => k == "TMPDIR" ? "/tmp/" : null).ToList();

        paths.Count.ShouldBe(5 * 10);
        paths.ShouldAllBe(p => p.StartsWith("/tmp/"));
    }

    // ----- Activity and privacy -----

    [Fact]
    public void Full_details_show_what_the_game_says_and_the_party()
    {
        var activity = DiscordActivity.From(State(), "lapis");

        activity["details"]!.GetValue<string>().ShouldBe("In a match");
        activity["state"]!.GetValue<string>().ShouldBe("Round 3");
        activity["assets"]!["large_text"]!.GetValue<string>().ShouldBe("Spacewar");
        activity["timestamps"]!["start"]!.GetValue<long>().ShouldBe(new DateTimeOffset(Started).ToUnixTimeSeconds());
        activity["party"]!["size"]!.AsArray().Select(n => n!.GetValue<int>()).ShouldBe([2, 4]);
    }

    [Fact]
    public void Game_name_only_shows_just_the_title()
    {
        var shown = State().For(PresencePrivacy.GameNameOnly)!;
        var activity = DiscordActivity.From(shown, "lapis");

        activity["details"]!.GetValue<string>().ShouldBe("Spacewar");
        activity.ContainsKey("state").ShouldBeFalse();
        activity.ContainsKey("party").ShouldBeFalse();
        State().For(PresencePrivacy.Off).ShouldBeNull();
        State().For(PresencePrivacy.FullDetailsWithCoop).ShouldNotBeNull();
    }

    [Fact]
    public void Long_and_tiny_strings_fit_what_discord_accepts()
    {
        var activity = DiscordActivity.From(State(details: new string('x', 300), state: "a"), "lapis");

        activity["details"]!.GetValue<string>().Length.ShouldBe(128);
        activity["state"]!.GetValue<string>().Length.ShouldBe(2);
        DiscordActivity.From(State(size: 5, max: 4), "lapis").ContainsKey("party").ShouldBeFalse();
    }

    // ----- The session and the sink -----

    [Fact]
    public async Task The_handshake_names_the_application_and_waits_for_ready()
    {
        var fake = new FakeDiscord();
        await using var sink = new DiscordPresenceSink(Options("98765"), fake);

        await sink.UpdateAsync(State());

        fake.Handshakes.Single()["client_id"]!.GetValue<string>().ShouldBe("98765");
        fake.Handshakes.Single()["v"]!.GetValue<int>().ShouldBe(1);
        sink.IsAvailable.ShouldBeTrue();
        await Eventually(() => fake.Count(IsSet) == 1);
        var args = fake.Commands.Single(IsSet)["args"]!;
        args["pid"]!.GetValue<int>().ShouldBe(4242);
        args["activity"]!["details"]!.GetValue<string>().ShouldBe("In a match");
    }

    [Fact]
    public async Task Without_a_client_id_nothing_connects()
    {
        var fake = new FakeDiscord();
        await using var sink = new DiscordPresenceSink(Options(""), fake);

        await sink.UpdateAsync(State());

        fake.Connections.ShouldBe(0);
        sink.IsAvailable.ShouldBeFalse();
        sink.IsConfigured.ShouldBeFalse();
    }

    [Fact]
    public async Task Discord_that_never_says_ready_is_given_up_on()
    {
        var fake = new FakeDiscord { Ready = false };
        await using var sink = new DiscordPresenceSink(Options() with { HandshakeTimeout = TimeSpan.FromMilliseconds(100), ReconnectInterval = TimeSpan.FromHours(1) }, fake);

        await sink.UpdateAsync(State());

        sink.IsAvailable.ShouldBeFalse();
        fake.Count(IsSet).ShouldBe(0);
    }

    [Fact]
    public async Task Discord_started_after_the_game_is_found_and_shown_the_presence()
    {
        var fake = new FakeDiscord { Running = false };
        await using var sink = new DiscordPresenceSink(Options(), fake);

        await sink.UpdateAsync(State());
        sink.IsAvailable.ShouldBeFalse();

        fake.Running = true;

        await Eventually(() => fake.Count(IsSet) == 1);
        sink.IsAvailable.ShouldBeTrue();
    }

    [Fact]
    public async Task Discord_restarting_gets_the_presence_again()
    {
        var fake = new FakeDiscord();
        await using var sink = new DiscordPresenceSink(Options(), fake);
        await sink.UpdateAsync(State());
        await Eventually(() => fake.Count(IsSet) == 1);

        fake.Quit();
        await Task.Delay(100);
        fake.Running = true;

        await Eventually(() => fake.Connections == 2 && fake.Count(IsSet) == 2);
    }

    [Fact]
    public async Task Clearing_sends_a_null_activity_and_stops_reconnecting()
    {
        var fake = new FakeDiscord();
        await using var sink = new DiscordPresenceSink(Options(), fake);
        await sink.UpdateAsync(State());
        await Eventually(() => fake.Count(IsSet) == 1);

        await sink.ClearAsync();

        await Eventually(() => fake.Count(IsSet) == 2);
        fake.Commands.Last(IsSet)["args"]!["activity"].ShouldBeNull();

        fake.Quit();
        fake.Running = true;
        await Task.Delay(200);
        fake.Connections.ShouldBe(1);
    }

    [Fact]
    public async Task A_ping_is_answered_with_a_pong_carrying_the_same_payload()
    {
        var fake = new FakeDiscord();
        await using var sink = new DiscordPresenceSink(Options(), fake);
        await sink.UpdateAsync(State());

        await fake.SendAsync(DiscordOpcode.Ping, """{"n":7}""");

        await Eventually(() => fake.Raw.Any(r => r.Item1 == DiscordOpcode.Pong && r.Item2 == """{"n":7}"""));
    }

    [Fact]
    public async Task A_transport_that_throws_is_just_discord_being_absent()
    {
        await using var sink = new DiscordPresenceSink(Options(), new ThrowingTransport());

        await sink.UpdateAsync(State());
        await sink.ClearAsync();

        sink.IsAvailable.ShouldBeFalse();
    }

    private sealed class ThrowingTransport : IDiscordTransport
    {
        public Task<Stream?> ConnectAsync(CancellationToken cancellationToken) => throw new IOException("no such pipe");
    }

    // ----- Fan-out -----

    private sealed class RecordingSink(string key, bool throws = false) : IPresenceSink
    {
        public List<PresenceState> Shown { get; } = [];
        public int Cleared { get; private set; }
        public string Key => key;
        public string DisplayName => key;
        public bool IsAvailable => true;

        public Task UpdateAsync(PresenceState state, CancellationToken cancellationToken = default)
        {
            if (throws) throw new InvalidOperationException("sink broke");
            Shown.Add(state);
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            if (throws) throw new InvalidOperationException("sink broke");
            Cleared++;
            return Task.CompletedTask;
        }
    }

    private sealed class PerSink(Dictionary<string, PresencePrivacy> map) : IPresencePrivacySource
    {
        public PresencePrivacy For(string sinkKey) => map.GetValueOrDefault(sinkKey, PresencePrivacy.Off);
    }

    [Fact]
    public async Task Each_sink_gets_the_presence_its_own_privacy_allows_and_a_broken_one_is_skipped()
    {
        var full = new RecordingSink("full");
        var basic = new RecordingSink("basic");
        var off = new RecordingSink("off");
        var broken = new RecordingSink("broken", throws: true);
        var privacy = new PerSink(new() { ["full"] = PresencePrivacy.FullDetailsWithCoop, ["basic"] = PresencePrivacy.GameNameOnly, ["broken"] = PresencePrivacy.FullDetailsWithCoop });
        var broadcaster = new PresenceBroadcaster([broken, full, basic, off], privacy);

        await broadcaster.GameStartedAsync(State());

        full.Shown.Single().Details.ShouldBe("In a match");
        basic.Shown.Single().Details.ShouldBeNull();
        off.Shown.ShouldBeEmpty();
    }

    [Fact]
    public async Task What_the_game_reports_is_merged_and_exiting_clears_every_sink()
    {
        var sink = new RecordingSink("full");
        var broadcaster = new PresenceBroadcaster([sink], new PerSink(new() { ["full"] = PresencePrivacy.FullDetailsWithCoop }));
        await broadcaster.GameStartedAsync(State(details: null, state: null, size: null, max: null));

        await broadcaster.ApplyGamePresenceAsync(Game, "On the moon", null, 1, 4);
        await broadcaster.ApplyGamePresenceAsync(Game, null, "Landing", null, null);

        var last = sink.Shown.Last();
        (last.Details, last.State, last.PartySize, last.PartyMax).ShouldBe(("On the moon", "Landing", 1, 4));

        await broadcaster.ApplyGamePresenceAsync(Game, null, null, null, null, clear: true);
        sink.Shown.Last().Details.ShouldBeNull();

        await broadcaster.GameExitedAsync(Game);
        sink.Cleared.ShouldBe(1);
        broadcaster.Shown.ShouldBeNull();
    }

    [Fact]
    public async Task When_the_newer_game_exits_the_older_one_is_shown_again()
    {
        var other = Guid.NewGuid();
        var sink = new RecordingSink("full");
        var broadcaster = new PresenceBroadcaster([sink], new PerSink(new() { ["full"] = PresencePrivacy.FullDetailsWithCoop }));
        await broadcaster.GameStartedAsync(State());
        await broadcaster.GameStartedAsync(State() with { GameId = other, Title = "Other" });

        await broadcaster.GameExitedAsync(other);

        broadcaster.Shown.ShouldBe(Game);
        sink.Shown.Last().Title.ShouldBe("Spacewar");
        sink.Cleared.ShouldBe(0);
    }
}
