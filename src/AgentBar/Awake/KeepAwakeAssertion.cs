using System;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// Holds the power request that keeps the PC (and maybe its display) awake.
///
/// One request at a time, renewed only when what it says changes — no timer, no timeout
/// to renew, so no gap in which the PC can drop off (a renewal loop that recreates a
/// short request every few seconds leaves part of every interval unguarded). The system
/// releases it when the process exits, crash included, because it is a kernel handle
/// the process owns, and `powercfg /requests` (elevated) shows it with its reason.
///
/// `PowerCreateRequest`/`PowerSetRequest` first: it carries a reason string, the twin of
/// the macOS assertion's name. `SetThreadExecutionState` is the fallback, for the rare
/// system where a power request cannot be created; it carries no reason and is tied to
/// the calling thread, so it must only ever be called from the UI thread.
public sealed class KeepAwakeAssertionHolder : IDisposable
{
    private IntPtr request = IntPtr.Zero;
    private bool usingThreadState;
    public KeepAwakeAssertion Kind { get; private set; } = KeepAwakeAssertion.None;
    private string reason = "";

    /// Holds `kind` with `reason` as its name. A new reason (a countdown that moved,
    /// "agents done") takes a new request before the old one is let go, so what
    /// `powercfg /requests` shows is always true and never has a gap.
    public void Apply(KeepAwakeAssertion kind, string reason)
    {
        if (kind == Kind && (kind == KeepAwakeAssertion.None || reason == this.reason)) return;
        var old = request;
        var oldKind = Kind;
        request = IntPtr.Zero;
        Kind = kind;
        this.reason = reason;
        var name = "AgentBar: " + reason;
        if (kind != KeepAwakeAssertion.None)
        {
            request = Create(kind, name);
            if (request == IntPtr.Zero)
            {
                // The fallback: one flag set, replacing whatever this thread set before.
                var flags = AwakeNative.ES_CONTINUOUS | AwakeNative.ES_SYSTEM_REQUIRED
                    | (kind == KeepAwakeAssertion.SystemAndDisplay ? AwakeNative.ES_DISPLAY_REQUIRED : 0);
                usingThreadState = AwakeNative.SetThreadExecutionState(flags) != 0;
            }
            else if (usingThreadState)
            {
                AwakeNative.SetThreadExecutionState(AwakeNative.ES_CONTINUOUS);
                usingThreadState = false;
            }
        }
        else if (usingThreadState)
        {
            AwakeNative.SetThreadExecutionState(AwakeNative.ES_CONTINUOUS);
            usingThreadState = false;
        }
        Release(old, oldKind);
    }

    private static IntPtr Create(KeepAwakeAssertion kind, string name)
    {
        var context = new AwakeNative.REASON_CONTEXT
        {
            Version = AwakeNative.PowerRequestContextVersion,
            Flags = AwakeNative.PowerRequestContextSimpleString,
            SimpleReasonString = name,
        };
        IntPtr h;
        try { h = AwakeNative.PowerCreateRequest(ref context); }
        catch (EntryPointNotFoundException) { return IntPtr.Zero; }
        if (h == IntPtr.Zero || h == AwakeNative.InvalidHandle) return IntPtr.Zero;
        var ok = AwakeNative.PowerSetRequest(h, AwakeNative.PowerRequestSystemRequired);
        if (ok && kind == KeepAwakeAssertion.SystemAndDisplay)
            ok = AwakeNative.PowerSetRequest(h, AwakeNative.PowerRequestDisplayRequired);
        if (!ok)
        {
            Release(h, kind);
            return IntPtr.Zero;
        }
        return h;
    }

    private static void Release(IntPtr h, KeepAwakeAssertion kind)
    {
        if (h == IntPtr.Zero) return;
        AwakeNative.PowerClearRequest(h, AwakeNative.PowerRequestSystemRequired);
        if (kind == KeepAwakeAssertion.SystemAndDisplay)
            AwakeNative.PowerClearRequest(h, AwakeNative.PowerRequestDisplayRequired);
        AwakeNative.CloseHandle(h);
    }

    public void Dispose() => Apply(KeepAwakeAssertion.None, "");
}
