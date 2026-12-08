using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// Allow on the island, made as deliberate as the request is far-reaching — the clock
/// half of macOS's `HoldButton`. With no hold it is the plain button it always was
/// (answers on release, inside). With one, it answers only after being held that long,
/// and letting go early answers nothing at all. Return held in the keyboard queue drives
/// the same clock.
///
/// Friction where it is earned, not everywhere: a `git status` is still a click. The
/// point is that `rm -rf` and `curl … | bash` can't be answered by the same reflex that
/// answers forty test runs a day.
public sealed class HoldClock
{
    /// Settings ▸ Approvals: whether far-reaching requests are held at all.
    public const string EnabledKey = "holdToAllowRisky";
    public static bool Enabled(IPrefsStore d) => d.GetBool(EnabledKey) ?? true;

    /// How long Allow is held for a request of this severity: none when the setting is off.
    public static double Duration(BlastSeverity severity, bool enabled) => enabled ? BlastSeverities.Hold(severity) : 0;

    public double Hold { get; }
    private readonly Action _onCommit;
    /// When the current press began; null while nobody is holding.
    public double? PressedAt { get; private set; }
    public bool Committed { get; private set; }
    public double Progress { get; private set; }
    public bool Holding => PressedAt is not null && Hold > 0 && !Committed;

    public HoldClock(double hold, Action onCommit)
    {
        Hold = Math.Max(0, hold);
        _onCommit = onCommit;
    }

    /// A press begins. A button with no hold answers on release instead, the way any
    /// button does, so a press that slides off it can still be taken back.
    public void Press(double now)
    {
        if (Committed || PressedAt is not null) return;
        PressedAt = now;
    }

    /// Advances the fill, and answers once the hold is complete.
    public void Tick(double now)
    {
        if (PressedAt is not { } start || Committed || Hold <= 0) return;
        Progress = Math.Min(1, (now - start) / Hold);
        // Compared on the elapsed time, with a hair of slack: 10.6 − 10 is not quite 0.6
        // in floating point, and a hold that lasted is not to be lost to it.
        if (now - start >= Hold - 1e-6) Commit();
    }

    /// The press ends. `inside` is whether it ended over the button. Early, it answers
    /// nothing and the fill drains back.
    public void Release(bool inside, double now)
    {
        if (PressedAt is null || Committed) return;
        if (Hold <= 0)
        {
            PressedAt = null;
            if (inside) Commit();
            return;
        }
        Tick(now);
        if (Committed) return;
        Cancel();
    }

    /// Abandons a hold in progress: the pointer left, or the queue moved on.
    public void Cancel()
    {
        if (Committed) return;
        PressedAt = null;
        Progress = 0;
    }

    /// Screen readers and switch access can't hold; pressing through them is as
    /// deliberate an act as a hold, so it answers.
    public bool AccessibilityPress()
    {
        if (Committed) return false;
        Commit();
        return true;
    }

    private void Commit()
    {
        Committed = true;
        PressedAt = null;
        Progress = 1;
        _onCommit();
    }

    public string Label(string title, bool holding) => Hold > 0 ? (holding ? "Keep holding…" : $"Hold to {title}") : title;
    public string? ToolTip => Hold > 0 ? "Hold to allow — this request reaches further than most" : null;
}

/// The keyboard queue's keys. Raw virtual-key codes, so a layout that moves letters
/// still finds Enter and the arrows where they are.
public enum QueueKey { Allow, Deny, Note, Always, Up, Down, Close }

public static class IslandQueueKeys
{
    public static QueueKey? KeyFor(int vk) => vk switch
    {
        0x0D => QueueKey.Allow,             // Enter (main and keypad)
        0x2E or 0x08 => QueueKey.Deny,      // Delete, Backspace
        0x4E => QueueKey.Note,              // N
        0x41 => QueueKey.Always,            // A
        0x26 => QueueKey.Up,
        0x28 => QueueKey.Down,
        0x1B => QueueKey.Close,             // Esc
        _ => null,
    };
}

/// What the island's state machine asks the view to do with a queue key.
public enum QueueCommand { None, PressAllow, ReleaseAllow, Deny, Always, Compose, Select, Beep, Close }

/// The island's state — the half of macOS's `IslandController` (and its Visibility,
/// Queue, Game and Composing extensions) that decides, with no window in it. The WPF
/// `IslandController` owns the panel, the timers and the views; it feeds this the
/// pointer, the stores and the clock, and redraws from what it reads back. That keeps
/// every rule CLAUDE.md rule 2 puts on the island testable here:
///
/// - only the pointer opens the panel (a fresh arrival, then a dwell), never a request;
/// - the keyboard is taken only on a deliberate act — a note, the queue shortcut, a
///   game opened from the ⋯ menu — and handed back on Esc, an empty queue, or the
///   panel losing it;
/// - a game pauses when the keys go and steps aside when something new waits.
public sealed class IslandHost
{
    public enum Mode { Collapsed, Expanded }

    /// Beyond this the panel would run down the screen; the rest are summarised.
    public const int MaxRows = 6;
    public const double ExpandedWidth = 460;
    /// Deliberately small. The collapsed island is a glance, not a panel.
    /// Smaller than the Mac's 30: there the top of the pill hides behind the notch and the
    /// menu bar, and only its chin shows; flush with a bare Windows edge all of it shows.
    public const double PillHeight = 26;
    /// Hover intent, not hover: the pill sits where title bars get clicked, and a panel
    /// that unfolds for every drive-by looks like a bug. A short dwell filters those out
    /// without being felt by anyone who actually aims at it.
    public const double Dwell = 0.30;
    /// A moment's grace on the way out, so crossing a gap between subviews — or the panel
    /// shrinking out from under the pointer — doesn't snap it shut.
    public const double Grace = 0.35;
    /// Opening needs a fresh arrival: the pointer must have been away this long.
    public const double FreshArrival = 1.0;
    public const double FlashFor = 1.6;
    /// A paused game is kept this long for "Back to the break"; after that the break is
    /// over and the next one starts fresh.
    public const double BreakKept = 15 * 60;
    public const double PollInterval = 0.12;

    public IReadOnlyList<Session> Sessions { get; private set; } = Array.Empty<Session>();
    public IReadOnlyList<ApprovalRequest> Requests { get; private set; } = Array.Empty<ApprovalRequest>();

    public bool Hovered { get; private set; }
    /// The debounced intent behind `Mode`. Only the dwell and grace timers (and an
    /// answer) may flip this — the stores tick about once a second while an agent works,
    /// and deciding the shape from the instantaneous hover there bypassed both timers.
    public bool WantsExpanded { get; private set; }
    /// A fresh arrival asked for the pill while it was hidden. Cleared only by the grace
    /// timer on the way out, so a pointer crossing a gap doesn't make the pill blink.
    public bool Peeking { get; private set; }
    public bool Hidden { get; private set; }
    /// Last moment the pointer was seen away from the island. Starts in the distant past
    /// so a pointer already lying there at launch counts as parked, not as arriving.
    public double LastAway { get; private set; } = double.NegativeInfinity;
    public double? ExpandAt { get; private set; }
    public double? CollapseAt { get; private set; }

    public (string Text, uint Tint)? Flash { get; private set; }
    public double? FlashUntil { get; private set; }

    /// The request whose card has its note field open. While set the panel takes keys,
    /// stays open when the pointer leaves, and holds its rows still.
    public string? Composing { get; private set; }

    public bool QueueOpen { get; private set; }
    public string? QueueSelection { get; private set; }

    public GameChoice? BreakChoice { get; private set; }
    /// A game exists (on screen, or put aside because work came in).
    public bool HasBreak => BreakChoice is not null;
    public bool BreakShown { get; private set; }
    public double? BreakSuspendedAt { get; private set; }
    public IReadOnlySet<string> BreakWaiting => _breakWaiting;
    private HashSet<string> _breakWaiting = new();

    /// Whether the panel currently holds the keyboard.
    public bool HasKeys { get; private set; }

    /// Held open for screenshots and layout work (`islandExpandDebug`).
    public bool HeldOpen { get; set; }

    /// The keyboard went to the panel. The view makes its window active and focuses
    /// the right element.
    public event Action? KeysTaken;
    /// The keyboard goes back. `reactivate` false when a click already sent the person
    /// somewhere else (a desk's terminal), so the app from before must not take the
    /// front back.
    public event Action<bool>? KeysHandedBack;
    /// The panel needs drawing again.
    public event Action<bool>? Rebuild;
    /// A game: pause / yield / stop / resume — the view owns it.
    public event Action<BreakEvent>? BreakChanged;

    public enum BreakEvent { Open, Resume, Pause, Yield, Stop }

    /// Read on every decision; the app swaps in its live switches.
    public Func<IslandVisibility.Inputs, bool> Shows { get; set; } = IslandVisibility.Shows;
    public Func<Presentation> Presentation { get; set; } = () => Surfaces.Presentation.Both;
    public Func<bool> HideWhenEmpty { get; set; } = () => false;
    public Func<bool> HideWhenAway { get; set; } = () => false;
    public Func<double> IdleSeconds { get; set; } = () => 0;
    public Func<bool> HasScreen { get; set; } = () => true;

    public Mode Current => (WantsExpanded || HeldOpen || Composing is not null || BreakShown || QueueOpen)
        ? Mode.Expanded : Mode.Collapsed;

    /// The collapsed pill is click-through: it floats over whatever the frontmost
    /// window keeps at its top edge (tab strips, toolbars), and a pill that eats those
    /// clicks is worse than no pill. Only the open panel takes the mouse.
    public bool ClickThrough => Current == Mode.Collapsed && !HeldOpen;

    /// The same set the menu lists, ordered for a panel: whatever needs the user first,
    /// then the working, then the finished. Stable within each group, so rows don't
    /// trade places on every poll.
    public IReadOnlyList<Session> VisibleSessions => Ordered(Sessions);

    public static IReadOnlyList<Session> Ordered(IReadOnlyList<Session> sessions)
        => sessions.Select((s, i) => (s, i)).OrderByDescending(p => p.s.Priority).ThenBy(p => p.i).Select(p => p.s).ToList();

    // MARK: - Stores

    /// Returns the request file names that arrived (new, or replaced under the same
    /// name) since the last call — the view drops its cached cards and choices for them.
    public IReadOnlyList<string> Apply(IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests,
                                       double now, IReadOnlySet<string>? seated = null)
    {
        Sessions = sessions;
        Requests = requests;
        var arrived = new List<string>();
        foreach (var r in requests)
        {
            if (_identity.TryGetValue(r.FileName, out var id) && id == r.Identity) continue;
            _identity[r.FileName] = r.Identity;
            arrived.Add(r.FileName);
        }
        var live = requests.Select(r => r.FileName).ToHashSet();
        foreach (var k in _identity.Keys.Where(k => !live.Contains(k)).ToList()) _identity.Remove(k);
        // Answered in the terminal, timed out, or replaced under the same name while a
        // note was being typed: the note has nothing left to go with.
        if (Composing is { } c && (!live.Contains(c) || arrived.Contains(c))) EndComposing(relayout: false);
        // Before the rebuild: a game that has to step aside should not be drawn once more.
        CheckBreakYield(now, seated);
        Refresh(true);
        CheckQueue();
        return arrived;
    }

    private readonly Dictionary<string, string> _identity = new();

    /// Everything waiting on the person right now, by a key that stays the same while it
    /// waits: request files, and sessions in an asking state.
    public IReadOnlySet<string> WaitingKeys
        => Requests.Select(r => "req:" + r.FileName)
            .Concat(Sessions.Where(s => s.State.WaitsOnHuman()).Select(s => "ses:" + s.Id))
            .ToHashSet();

    // MARK: - Pointer

    /// The single source of hover truth, read from geometry on the poll. Two guards
    /// carry the whole interaction: opening needs a fresh arrival (a pointer parked at
    /// the top since forever doesn't mean "open"), and the dwell filters drive-bys.
    /// `inside` is the hover zone, or the panel while it is on screen.
    public void Pointer(bool inside, double now)
    {
        if (Flash is not null) return;
        if (!inside) LastAway = now;
        if (inside == Hovered) return;
        if (inside && Current == Mode.Collapsed && now - LastAway > FreshArrival) return;
        Hover(inside, now);
    }

    public void Hover(bool inside, double now)
    {
        Hovered = inside;
        ExpandAt = null;
        CollapseAt = null;
        if (inside)
        {
            // A hidden pill answers the arrival first: back on screen now, so the pointer
            // has something to dwell on; the dwell opens it as usual.
            if (!Peeking)
            {
                var wasHidden = Hidden;
                Peeking = true;
                if (wasHidden) Refresh(true);
            }
            if (WantsExpanded) return;
            ExpandAt = now + Dwell;
            return;
        }
        CollapseAt = now + Grace;
    }

    /// Fires whatever timer is due. Call on the poll.
    public void Tick(double now)
    {
        if (ExpandAt is { } e && now >= e)
        {
            ExpandAt = null;
            if (Hovered)
            {
                WantsExpanded = true;
                Refresh(true);
            }
        }
        if (CollapseAt is { } c && now >= c)
        {
            CollapseAt = null;
            // A note half typed is not abandoned by the pointer drifting off.
            if (!Hovered && Composing is null && !BreakShown && !QueueOpen)
            {
                WantsExpanded = false;
                Peeking = false;
                Refresh(true);
            }
        }
        if (FlashUntil is { } f && now >= f)
        {
            Flash = null;
            FlashUntil = null;
            Refresh(true);
        }
    }

    /// Whether the pill wants to be away. Opt-in, twice (`IslandVisibility`); a flash
    /// finishes before the exit, and a pending request keeps the pill up.
    public bool WantsHidden
    {
        get
        {
            var hideWhenAway = HideWhenAway();
            return !Shows(new IslandVisibility.Inputs
            {
                Presentation = Presentation(),
                HasSessions = Sessions.Count > 0,
                HasRequests = Requests.Count > 0,
                Open = WantsExpanded || Composing is not null || BreakShown || QueueOpen || HeldOpen,
                Flashing = Flash is not null,
                Peeking = Peeking,
                HideWhenEmpty = HideWhenEmpty(),
                HideWhenAway = hideWhenAway,
                IdleSeconds = hideWhenAway ? IdleSeconds() : 0,
            });
        }
    }

    /// Re-decides hidden or not, and asks the view to draw. A hidden panel can't hear
    /// the pointer leave — the hover intent is cleared, or the next un-hide would open
    /// expanded on its own.
    public void Refresh(bool animated)
    {
        if (!Presentation().ShowsIsland() || !HasScreen() || WantsHidden)
        {
            ExpandAt = null;
            CollapseAt = null;
            WantsExpanded = false;
            Hovered = false;
            Peeking = false;
            Hidden = true;
        }
        else Hidden = false;
        Rebuild?.Invoke(animated);
    }

    // MARK: - Flash

    /// The pill says `text` for a beat — an answer's echo, or the queue saying there is
    /// nothing in it.
    public void FlashText(string text, uint tint, double now)
    {
        Flash = (text, tint);
        FlashUntil = now + FlashFor;
        Refresh(true);
    }

    /// Echo the choice in the pill — "✓ Allowed" — for a beat. Defer skips the flash:
    /// the hand-off itself is the feedback.
    public void FlashAnswer(string behavior, bool plan, double now)
    {
        // The keyboard queue stays open on the next request; a click closes.
        WantsExpanded = QueueOpen;
        ExpandAt = null;
        CollapseAt = null;
        var f = FlashFor_(behavior, plan);
        Flash = f;
        FlashUntil = f is null ? null : now + FlashFor;
        Refresh(true);
    }

    public static (string Text, uint Tint)? FlashFor_(string behavior, bool plan) => behavior switch
    {
        // Honest tense for plans: what went out is the dialog keystroke, and the
        // session's own dialog has the last word.
        "allow" => (plan ? "Approving plan…" : "✓ Allowed", Palette.Green),
        "always" => ("✓ Always allowed", Palette.Green),
        "answer" => ("✓ Answered", Palette.Green),
        // Sending a plan back is a neutral outcome, not a refusal.
        "deny" when plan => ("✎ Planning on", Palette.White(0.85)),
        "denyNote" when plan => ("✎ Sent back", Palette.White(0.85)),
        "deny" => ("✕ Denied", Palette.SoftRed),
        // Still a refusal, but one that told the agent where to go instead.
        "denyNote" => ("✕ Denied · told it", Palette.SoftRed),
        _ => null,
    };

    // MARK: - Pill

    /// What the pill says. The panel never opens by itself, so the pill is the only
    /// thing a waiting session gets to say — it has to name the wait, not just animate.
    /// Kept short on purpose.
    public string PillText(string word, string? recapPill = null)
    {
        if (Flash is { } f) return f.Text;
        if (recapPill is not null) return recapPill;
        return VisibleSessions.FirstOrDefault()?.State switch
        {
            SessionState.Permission => "approve?",
            SessionState.Question => "answer?",
            SessionState.Error => "failed",
            _ => string.IsNullOrEmpty(word) ? "" : word + "…",
        };
    }

    /// Two rows name different models — the only case where the chip tells them apart.
    public static bool ModelsDiffer(IEnumerable<string?> chips) => chips.Where(c => c is not null).Distinct().Count() > 1;

    public static string DeferTitle(Session s, bool plan = false)
    {
        var verb = plan ? "Review" : "Answer";
        return s.Entrypoint == "claude-desktop" ? $"{verb} in Claude" : $"{verb} in terminal";
    }

    public static string More(int n) => $"+{n} more session{(n == 1 ? "" : "s")}";

    /// A question card with no options names the question: the label without its ❓.
    public static string QuestionText(Session s)
    {
        var q = s.Label ?? "";
        if (q.StartsWith("❓", StringComparison.Ordinal)) q = q["❓".Length..].Trim();
        return q.Length == 0 ? $"{s.Agent.Name} has a question" : q;
    }

    // MARK: - Composing

    public void BeginComposing(string fileName)
    {
        // One note at a time: opening a second card's field closes the first (the view
        // closes that card's field when Composing changes).
        Composing = fileName;
        CollapseAt = null;
        TakeKeys();
    }

    public void EndComposing(bool relayout = true)
    {
        if (Composing is null) return;
        Composing = null;
        // Open exactly as far as the pointer says: it may have left long ago (the grace
        // timer was held off while typing). A peek ends the same way.
        WantsExpanded = Hovered;
        Peeking = Hovered;
        HandBack(true);
        if (relayout) Refresh(true);
    }

    // MARK: - Queue

    /// Requests the queue answers, in the order the panel lists them.
    public IReadOnlyList<ApprovalRequest> QueueRequests
        => VisibleSessions.Take(MaxRows)
            .SelectMany(s => s.State == SessionState.Permission
                ? Requests.Where(r => r.SessionId == s.Id && r.Questions is null)
                : Enumerable.Empty<ApprovalRequest>())
            .ToList();

    /// The shortcut. Returns false when there is nothing to do (the pill flashed
    /// "Nothing waiting", or the island is not showing).
    public bool BeginQueue(double now, string? selecting = null)
    {
        if (!Presentation().ShowsIsland()) return false;
        var waiting = QueueRequests;
        if (waiting.Count == 0)
        {
            FlashText("Nothing waiting", Palette.White(0.85), now);
            return false;
        }
        if (BreakShown) YieldBreak(now);
        if (Composing is not null) EndComposing(relayout: false);
        QueueSelection = (selecting is not null ? waiting.FirstOrDefault(r => r.FileName == selecting)?.FileName : null)
            ?? waiting[0].FileName;
        QueueOpen = true;
        ExpandAt = null;
        CollapseAt = null;
        WantsExpanded = true;
        Refresh(true);
        TakeKeys();
        return true;
    }

    /// Esc, an empty queue, or the keyboard went elsewhere.
    public void EndQueue(bool handBack = true)
    {
        if (!QueueOpen) return;
        QueueOpen = false;
        QueueSelection = null;
        if (!handBack) return;
        WantsExpanded = Hovered;
        Peeking = Hovered;
        HandBack(true);
        Refresh(true);
    }

    /// After every store change: the picked request may have been answered (here or
    /// anywhere else). Move to the next one, or close when none is left.
    public void CheckQueue()
    {
        if (!QueueOpen) return;
        var waiting = QueueRequests;
        if (waiting.Count == 0) { EndQueue(); return; }
        if (!waiting.Any(r => r.FileName == QueueSelection)) QueueSelection = waiting[0].FileName;
        WantsExpanded = true;
    }

    /// One key. A held key repeats; the caller passes only the first press (`down`) and
    /// the release, or holding Enter would read as a hundred presses.
    public QueueCommand QueueKeyPressed(QueueKey key, bool down)
    {
        if (!QueueOpen) return QueueCommand.None;
        var waiting = QueueRequests;
        var index = waiting.ToList().FindIndex(r => r.FileName == QueueSelection);
        if (index < 0) { CheckQueue(); return QueueCommand.None; }
        switch (key)
        {
            case QueueKey.Allow: return down ? QueueCommand.PressAllow : QueueCommand.ReleaseAllow;
            case QueueKey.Deny when down: return QueueCommand.Deny;
            case QueueKey.Always when down: return QueueCommand.Always;
            case QueueKey.Note when down:
                // The note takes the keyboard from here; the queue is over once it does.
                QueueOpen = false;
                var file = QueueSelection!;
                QueueSelection = null;
                Composing = file;
                return QueueCommand.Compose;
            case QueueKey.Up when down:
            case QueueKey.Down when down:
                var next = key == QueueKey.Up ? index - 1 : index + 1;
                if (next < 0 || next >= waiting.Count) return QueueCommand.Beep;
                QueueSelection = waiting[next].FileName;
                return QueueCommand.Select;
            case QueueKey.Close when down:
                EndQueue();
                return QueueCommand.Close;
        }
        return QueueCommand.None;
    }

    // MARK: - Keys lost

    /// The panel lost the keyboard (a click elsewhere, Alt+Tab). The queue closes, a
    /// game pauses — never running where nobody is looking — and a note keeps its field.
    public void KeysLost()
    {
        if (!HasKeys) return;
        if (QueueOpen && Composing is null)
        {
            QueueOpen = false;
            QueueSelection = null;
            HasKeys = false;
            WantsExpanded = Hovered;
            Peeking = Hovered;
            Refresh(true);
            return;
        }
        if (BreakShown) BreakChanged?.Invoke(BreakEvent.Pause);
        if (Composing is null && !BreakShown) HasKeys = false;
    }

    /// A paused game was clicked: it wants the keyboard back.
    public void GameWantsKeys()
    {
        if (!BreakShown) return;
        TakeKeys();
        BreakChanged?.Invoke(BreakEvent.Resume);
    }

    private void TakeKeys()
    {
        HasKeys = true;
        KeysTaken?.Invoke();
    }

    private void HandBack(bool reactivate)
    {
        if (!HasKeys) return;
        HasKeys = false;
        KeysHandedBack?.Invoke(reactivate);
    }

    // MARK: - Take a break

    /// The last game played first; the office after the games.
    public static IReadOnlyList<GameChoice> MenuOrder(IPrefsStore d)
        => GameChoices.GameOrder(d).Append(GameChoice.Office).ToList();

    public abstract record BreakMenuEntry
    {
        public sealed record Header(string Title) : BreakMenuEntry;
        public sealed record Pick(GameChoice Choice, string Title, string ToolTip) : BreakMenuEntry;
        public sealed record Back(GameChoice Choice, string Title) : BreakMenuEntry;
    }

    /// The ⋯ menu's rows for it: the games on offer, the last one played first — or the
    /// one put aside, to go back to.
    public IReadOnlyList<BreakMenuEntry> BreakMenu(IPrefsStore d, int score, double now)
    {
        if (BreakSuspendedAt is { } s && now - s > BreakKept) DropBreak();
        if (BreakChoice is { } choice) return new[] { new BreakMenuEntry.Back(choice, GameChoices.BackTitle(choice, score)) };
        var rows = new List<BreakMenuEntry> { new BreakMenuEntry.Header("Take a break") };
        foreach (var c in MenuOrder(d))
            rows.Add(new BreakMenuEntry.Pick(c, GameChoices.Title(c) + "…",
                GameChoices.Detail(c) + (GameChoices.IsGame(c)
                    ? " It steps aside the moment an agent needs you."
                    : " A session at a desk that needs you raises its hand; anyone else steps it aside.")));
        return rows;
    }

    /// Opens `choice` (or the game put aside, or the last one played). Choosing the other
    /// game ends the one put aside: one break at a time. Returns the choice to open and
    /// whether the view must make a new game (false: resume the one put aside).
    public (GameChoice Choice, bool Fresh)? BeginBreak(GameChoice? choice, GameChoice last, double now)
    {
        if (!Presentation().ShowsIsland()) return null;
        if (Composing is not null) EndComposing(relayout: false);
        if (QueueOpen) EndQueue(handBack: false);
        if (choice is { } c && BreakChoice is { } current && current != c) DropBreak();
        if (BreakSuspendedAt is { } s && now - s > BreakKept) DropBreak();
        var pick = choice ?? BreakChoice ?? last;
        var fresh = BreakChoice is null;
        BreakChoice = pick;
        BreakSuspendedAt = null;
        // What is already waiting was the person's to leave for later; only what arrives
        // after this does the game step aside for.
        _breakWaiting = WaitingKeys.ToHashSet();
        BreakShown = true;
        ExpandAt = null;
        CollapseAt = null;
        WantsExpanded = true;
        if (fresh) BreakChanged?.Invoke(BreakEvent.Open);
        Refresh(true);
        TakeKeys();
        BreakChanged?.Invoke(BreakEvent.Resume);
        return (pick, fresh);
    }

    /// Esc or Close: the game is over, and the island is the island again.
    public void EndBreak()
    {
        if (BreakChoice is null) return;
        DropBreak();
        HandBackKeys(stayOpen: false, reactivate: true);
    }

    /// Something new waits on the person: the game steps aside, kept for later.
    public void YieldBreak(double now)
    {
        if (BreakChoice is null || !BreakShown) return;
        BreakChanged?.Invoke(BreakEvent.Yield);
        BreakShown = false;
        BreakSuspendedAt = now;
        HandBackKeys(stayOpen: true, reactivate: true);
    }

    /// On every store change. `seated` is the office's sessions with a desk, when the
    /// office is the break; null for a game.
    public void CheckBreakYield(double now, IReadOnlySet<string>? seated)
    {
        if (!BreakShown) return;
        var waiting = WaitingKeys;
        bool yields;
        if (BreakChoice == GameChoice.Office && seated is not null)
        {
            var requestSessions = new Dictionary<string, string>();
            foreach (var r in Requests) requestSessions.TryAdd(r.FileName, r.SessionId);
            yields = Office.Yields(_breakWaiting, waiting, seated, requestSessions);
        }
        else yields = BreakGame.Yields(_breakWaiting, waiting);
        if (yields) YieldBreak(now);
        // Something answered meanwhile: forget it, so a new one still counts.
        else _breakWaiting.IntersectWith(waiting);
    }

    public enum OfficeOutcome { None, ShowRows, Focus }

    /// A desk in the office was clicked. A raised hand closes the office onto the rows,
    /// the request among them — it never focuses that session, which would hand its
    /// request back to the terminal. Any other desk brings its terminal forward and the
    /// office closes without taking the keys back from it.
    public OfficeOutcome OfficePicked(Office.Target target)
    {
        if (BreakChoice != GameChoice.Office) return OfficeOutcome.None;
        if (target.Kind == Office.TargetKind.ShowRequest) return ShowRows();
        var s = Sessions.FirstOrDefault(x => x.Id == target.SessionId);
        if (s is null) return OfficeOutcome.None;
        // It started waiting since the room was drawn: the rows, not the terminal.
        if (s.State.WaitsOnHuman()) return ShowRows();
        DropBreak();
        HandBackKeys(stayOpen: false, reactivate: false);
        return OfficeOutcome.Focus;

        OfficeOutcome ShowRows()
        {
            DropBreak();
            HandBackKeys(stayOpen: true, reactivate: true);
            return OfficeOutcome.ShowRows;
        }
    }

    private void DropBreak()
    {
        if (BreakChoice is not null) BreakChanged?.Invoke(BreakEvent.Stop);
        BreakChoice = null;
        BreakShown = false;
        BreakSuspendedAt = null;
        _breakWaiting = new HashSet<string>();
    }

    private void HandBackKeys(bool stayOpen, bool reactivate)
    {
        if (stayOpen)
        {
            // The rows, with what is waiting in them, until the pointer says otherwise.
            WantsExpanded = true;
            Peeking = true;
        }
        else
        {
            WantsExpanded = Hovered;
            Peeking = Hovered;
        }
        HandBack(reactivate);
        Refresh(true);
    }

    /// The presentation switched or the app is stopping: forget the hover intent.
    public void Stop()
    {
        ExpandAt = null;
        CollapseAt = null;
        WantsExpanded = false;
        Hovered = false;
        Peeking = false;
    }
}
