namespace AgentBar.Core.Awake;

/// "Start by itself": conditions the person chose in Settings ▸ Awake Triggers that hold
/// the PC awake without a click. The amendment to rule 2 (CLAUDE.md): a trigger the
/// person set up may start Keep Awake, the way a rule they wrote may answer — every hold
/// names its trigger, no link, agent or rule can create one, and the closed lid still
/// needs a click.
public enum KeepAwakeTriggerKind
{
    /// "When an agent starts working": "while agents work", armed all the time.
    Agents,
    Charger,
    Display,
    /// An app, by its executable (`KeepAwakeTrigger.AppId`).
    App,
    /// Any app that has asked Windows not to sleep (`AppSleepRequests`).
    Asking,
}

public readonly record struct KeepAwakeTrigger(KeepAwakeTriggerKind Kind, string? AppId = null)
{
    public static KeepAwakeTrigger Agents => new(KeepAwakeTriggerKind.Agents);
    public static KeepAwakeTrigger Charger => new(KeepAwakeTriggerKind.Charger);
    public static KeepAwakeTrigger Display => new(KeepAwakeTriggerKind.Display);
    public static KeepAwakeTrigger Asking => new(KeepAwakeTriggerKind.Asking);
    public static KeepAwakeTrigger App(string id) => new(KeepAwakeTriggerKind.App, id);
}

/// What the triggers are set to.
public sealed record KeepAwakeTriggerSettings
{
    public bool Agents { get; init; }
    public bool Charger { get; init; }
    public bool Display { get; init; }
    /// Executable paths, in the order they were added. macOS keeps bundle ids; Windows
    /// has none, so an app is the .exe the person picked (`KeepAwakeTriggerPolicy.AppKey`).
    public IReadOnlyList<string> Apps { get; init; } = Array.Empty<string>();
    /// "When an app asks the PC to stay awake".
    public bool Asking { get; init; }

    public bool Any => Agents || Charger || Display || Apps.Count > 0 || Asking;

    public bool Equals(KeepAwakeTriggerSettings? other) =>
        other is not null && Agents == other.Agents && Charger == other.Charger && Display == other.Display
        && Asking == other.Asking && Apps.SequenceEqual(other.Apps);

    public override int GetHashCode() => HashCode.Combine(Agents, Charger, Display, Asking, Apps.Count);
}

/// What the PC looks like right now, as the trigger watch reads it. The Win32 side
/// implements it; tests pass a fake. Each property is read only when a trigger that
/// needs it is switched on (`KeepAwakeTriggerConditions.Read`), so a switched-off trigger
/// costs nothing — no process walk, no display query.
public interface IAwakeInputs
{
    /// On AC power. A PC with no battery is always plugged in.
    bool PluggedIn { get; }
    /// A display other than the built-in panel is connected (`DisplayKinds`).
    bool ExternalDisplay { get; }
    /// The running processes' app keys (`KeepAwakeTriggerPolicy.AppKey`).
    IReadOnlySet<string> RunningApps { get; }
    /// Names of the apps asking Windows not to sleep, sorted. Empty where that cannot be
    /// read (`AppSleepRequests`).
    IReadOnlyList<string> AppsAsking { get; }
}

/// What the PC looks like right now, as far as triggers care.
public sealed record KeepAwakeTriggerConditions
{
    public bool PluggedIn { get; init; }
    public bool ExternalDisplay { get; init; }
    /// App keys of running processes.
    public IReadOnlySet<string> RunningApps { get; init; } = new HashSet<string>();
    /// A local session is working (`KeepAwakePolicy.IsLocalWork`).
    public bool AgentsWorking { get; init; }
    /// Names of the apps asking Windows not to sleep, sorted.
    public IReadOnlyList<string> Asking { get; init; } = Array.Empty<string>();

    /// Reads the conditions now, only those a switched-on trigger needs. `agentsWorking`
    /// is the caller's.
    public static KeepAwakeTriggerConditions Read(IAwakeInputs inputs, KeepAwakeTriggerSettings watching,
                                                  bool agentsWorking) => new()
    {
        AgentsWorking = agentsWorking,
        PluggedIn = watching.Charger && inputs.PluggedIn,
        ExternalDisplay = watching.Display && inputs.ExternalDisplay,
        RunningApps = watching.Apps.Count > 0 ? inputs.RunningApps : new HashSet<string>(),
        Asking = watching.Asking ? inputs.AppsAsking : Array.Empty<string>(),
    };
}

/// A trigger holding the PC up, and how to say so.
public sealed record TriggerHold(KeepAwakeTrigger Trigger, KeepAwakeMode Mode, string Because);

public static class KeepAwakeTriggerPolicy
{
    /// How a picked app is matched against what runs: its executable's file name, lower
    /// case, without ".exe". Not the full path: apps that update themselves into a new
    /// versioned folder (Discord, Slack, Claude) keep the name and move the path. Both
    /// separators are honoured so a Windows path reads the same on any machine.
    public static string AppKey(string idOrPath)
    {
        var name = idOrPath;
        var cut = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (cut >= 0) name = name[(cut + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.ToLowerInvariant();
    }

    /// Whether the trigger's condition is true now. The agents trigger is "true" while an
    /// agent works: that is what a snooze of it waits out.
    public static bool IsMet(KeepAwakeTrigger t, KeepAwakeTriggerConditions c) => t.Kind switch
    {
        KeepAwakeTriggerKind.Agents => c.AgentsWorking,
        KeepAwakeTriggerKind.Charger => c.PluggedIn,
        KeepAwakeTriggerKind.Display => c.ExternalDisplay,
        KeepAwakeTriggerKind.App => t.AppId is not null && c.RunningApps.Contains(AppKey(t.AppId)),
        _ => c.Asking.Count > 0,
    };

    /// The trigger that holds, if any. Conditions that are true now come first, each as
    /// "until it stops being true"; the agents trigger, which is armed all the time, comes
    /// last, as "while agents work".
    public static TriggerHold? Hold(KeepAwakeTriggerSettings s, KeepAwakeTriggerConditions c,
                                    IReadOnlySet<KeepAwakeTrigger> snoozed, Func<string, string> appName)
    {
        foreach (var id in s.Apps)
        {
            if (!snoozed.Contains(KeepAwakeTrigger.App(id)) && c.RunningApps.Contains(AppKey(id)))
                return new TriggerHold(KeepAwakeTrigger.App(id), KeepAwakeMode.Indefinite, $"{appName(id)} is running");
        }
        if (s.Asking && !snoozed.Contains(KeepAwakeTrigger.Asking) && c.Asking.Count > 0)
        {
            var more = c.Asking.Count > 1 ? $" and {c.Asking.Count - 1} more" : "";
            return new TriggerHold(KeepAwakeTrigger.Asking, KeepAwakeMode.Indefinite,
                                   $"{c.Asking[0]}{more} asks to stay awake");
        }
        if (s.Display && !snoozed.Contains(KeepAwakeTrigger.Display) && c.ExternalDisplay)
            return new TriggerHold(KeepAwakeTrigger.Display, KeepAwakeMode.Indefinite, "a display is connected");
        if (s.Charger && !snoozed.Contains(KeepAwakeTrigger.Charger) && c.PluggedIn)
            return new TriggerHold(KeepAwakeTrigger.Charger, KeepAwakeMode.Indefinite, "plugged in");
        if (s.Agents && !snoozed.Contains(KeepAwakeTrigger.Agents))
            return new TriggerHold(KeepAwakeTrigger.Agents, KeepAwakeMode.WhileAgentsWork, "an agent works");
        return null;
    }

    /// A snooze lasts until its condition goes away; then the trigger is armed again for
    /// the next time it comes true. Returns the snoozes that still stand.
    public static HashSet<KeepAwakeTrigger> LiftSnoozes(IEnumerable<KeepAwakeTrigger> snoozed,
                                                        KeepAwakeTriggerConditions c) =>
        snoozed.Where(t => IsMet(t, c)).ToHashSet();
}

/// Which connected displays are the built-in panel. macOS asks `CGDisplayIsBuiltin`; on
/// Windows the honest equivalent is the output technology `QueryDisplayConfig` reports
/// for each active path's target.
public static class DisplayKinds
{
    // DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY values that mean "the panel in the lid".
    public const uint Lvds = 6;
    public const uint DisplayPortEmbedded = 11;
    public const uint UdiEmbedded = 13;
    public const uint Internal = 0x80000000;

    public static bool IsBuiltIn(uint outputTechnology) =>
        outputTechnology is Lvds or DisplayPortEmbedded or UdiEmbedded or Internal;

    /// Any active target that is not the built-in panel. A desktop's only monitor is
    /// external, the same as a Mac mini's.
    public static bool ExternalConnected(IEnumerable<uint> outputTechnologies) =>
        outputTechnologies.Any(t => !IsBuiltIn(t));
}
