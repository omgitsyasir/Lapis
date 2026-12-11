using Lapis.Launcher.Core.Catalog;
using Shouldly;

namespace Lapis.Launcher.Core.Tests;

public sealed class StateAndGuardTests
{
    [Theory]
    [InlineData(GameState.Catalog, GameState.Queued, true)]
    [InlineData(GameState.Queued, GameState.Transferring, true)]
    [InlineData(GameState.Transferring, GameState.Staged, true)]
    [InlineData(GameState.Transferring, GameState.Installed, true)]
    [InlineData(GameState.Staged, GameState.Installed, true)]
    [InlineData(GameState.Installed, GameState.Running, true)]
    [InlineData(GameState.Running, GameState.Installed, true)]
    [InlineData(GameState.Queued, GameState.Installed, false)]
    [InlineData(GameState.Queued, GameState.Running, false)]
    [InlineData(GameState.Catalog, GameState.Running, false)]
    [InlineData(GameState.Running, GameState.Queued, false)]
    [InlineData(GameState.Transferring, GameState.Running, false)]
    public void The_state_machine_allows_only_the_real_transitions(GameState from, GameState to, bool allowed)
        => GameStateTransitions.IsAllowed(from, to).ShouldBe(allowed);

    [Fact]
    public void Staying_in_a_state_is_always_allowed()
    {
        foreach (var state in Enum.GetValues<GameState>())
            GameStateTransitions.IsAllowed(state, state).ShouldBeTrue();
    }

    [Theory]
    [InlineData("Denuvo", null, true)]
    [InlineData("Denuvo Anti-Tamper", null, true)]
    [InlineData("VMProtect", null, true)]
    [InlineData("SteamStub", null, false)]
    [InlineData(null, "EasyAntiCheat", true)]
    [InlineData(null, "Easy Anti-Cheat", true)]
    [InlineData(null, "EAC", true)]
    [InlineData(null, "BattlEye", true)]
    [InlineData(null, "Vanguard", true)]
    [InlineData(null, null, false)]
    public void The_guard_blocks_Denuvo_class_DRM_and_kernel_anti_cheat(string? drm, string? antiCheat, bool blocked)
    {
        var protection = new ProtectionInfo(drm == null ? [] : [drm], antiCheat == null ? [] : [antiCheat]);
        var result = Acquisition.Pipeline.OverlayGuard.Check(protection);

        result.Blocked.ShouldBe(blocked);
        (result.Reason != null).ShouldBe(blocked);
    }

    [Fact]
    public void A_store_notice_naming_Denuvo_blocks_too()
        => Acquisition.Pipeline.OverlayGuard.Check(new ProtectionInfo([], [], Notice: "Uses Denuvo Anti-Tamper")).Blocked.ShouldBeTrue();
}
