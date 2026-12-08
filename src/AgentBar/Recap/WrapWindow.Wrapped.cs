using System.Windows;
using System.Windows.Media.Imaging;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// The Wrapped half of Your Day's window: **Year** puts `WrappedView` over the card,
/// adds the year up off the UI thread, and plays the slides once. It opens only from
/// the Year segment, a menu click (`ShowYear`) or an `agentbar://year` link — never on
/// a schedule (rule 2) — and a link only opens it: saving, copying and sharing are
/// each a click on the Share menu.
public sealed partial class WrapWindow
{
    private WrappedView? wrappedView;

    /// The year on screen (the placeholder until it has been added up).
    public Wrapped Year => wrappedView?.Wrap ?? Wrapped.Placeholder();

    /// Wrapped as it leaves the PC, by the same box as the day: without project
    /// names unless the person ticked it.
    private Wrapped ExportedYear => IncludeNames ? Year : Year.ShareSafe();

    partial void YearReload(int ticket, ref bool handled)
    {
        handled = true;
        if (wrappedView is null)
        {
            wrappedView = new WrappedView
            {
                Width = WrapExportPlan.CardWidth,
                Height = WrapExportPlan.CardHeight,
            };
            wrappedView.OnCopy = CopyCard;
        }
        var view = wrappedView;
        view.Load(Wrapped.Placeholder());
        view.Stop();
        ShowPane(view);
        _ = LoadYearAsync(ticket, view);
    }

    private async Task LoadYearAsync(int ticket, WrappedView view)
    {
        Wrapped year;
        try
        {
            var ledger = LedgerSource;
            year = await Task.Run(() => Wrapped.Load(ledger: ledger));
        }
        catch (Exception e)
        {
            if (IsCurrent(ticket)) Say($"Could not add it up: {e.Message}");
            return;
        }
        if (!IsCurrent(ticket) || !ShowingYear) return;
        view.Load(year);
        // Its clock runs only while the window is on screen; minimised, the slides wait
        // on the first one and Space plays them.
        if (IsVisible && WindowState != WindowState.Minimized) view.Play();
    }

    partial void YearStop() => wrappedView?.Stop();

    partial void YearPending(ref bool pending) => pending = wrappedView?.Wrap.Pending ?? true;

    partial void YearCard(ref BitmapSource? card) => card = WrappedExport.SummaryCard(ExportedYear);

    partial void YearText(ref string? text) => text = WrappedRenderer.Spoken(ExportedYear);

    partial void YearFileName(string ext, string suffix, ref string? name) =>
        name = WrapExportPlan.WrappedFileName(Year.Year, ext, suffix);

    partial void ShareRow(WrapExportPlan.ShareAction action, ref bool handled)
    {
        switch (action)
        {
            case WrapExportPlan.ShareAction.SaveWrappedCard: handled = true; SaveWrappedCard(); break;
            case WrapExportPlan.ShareAction.SaveWrappedVideo: handled = true; _ = SaveWrappedVideo(); break;
            case WrapExportPlan.ShareAction.SaveArena: handled = true; SaveArena(); break;
        }
    }

    private void SaveWrappedCard()
    {
        if (busy || !Ready()) return;
        var year = ExportedYear;
        _ = SaveAsync(FileName("png"), null, (path, _, _) =>
        {
            WrapExport.SavePng(WrappedExport.SummaryCard(year), path);
            return Task.CompletedTask;
        });
    }

    /// "Save Wrapped as Video…": the MP4 and the GIF beside it — or, on a Windows
    /// without an H.264 encoder, the GIF alone, saying why.
    private async Task SaveWrappedVideo()
    {
        if (busy || !Ready()) return;
        var year = ExportedYear;
        if (!await RecapEncoder.ProbeMp4Async())
        {
            await SaveAsync(FileName("gif"), "GIF", (path, p, ct) => WrappedExport.WriteGifAsync(year, path, p, ct),
                            note: $"no MP4 here: {RecapEncoder.Mp4UnavailableReason ?? "no H.264 encoder"}");
            return;
        }
        await SaveAsync(FileName("mp4"), "video", (path, p, ct) => WrappedExport.WriteVideoAsync(year, path, p, ct));
    }

    /// The Agent Arena over what is on screen: the year's from its day lines; a day,
    /// a week or a month from the journals directly (read off the UI thread).
    private void SaveArena()
    {
        if (busy || !Ready()) return;
        if (ShowingYear)
        {
            var year = Year;
            var title = $"Agent Arena · {year.Year}";
            var span = WrappedRenderer.ArenaSpan(year);
            _ = SaveAsync(FileName("png", WrapExportPlan.ArenaSuffix), null, (path, _, _) =>
            {
                WrapExport.SavePng(WrappedExport.ArenaCard(year.Arena, title, span), path);
                return Task.CompletedTask;
            });
            return;
        }
        var range = Range;
        var end = Wrap.End;
        var ledger = LedgerSource;
        var (t, s) = WrapExportPlan.ArenaWords(range);
        _ = SaveAsync(FileName("png", WrapExportPlan.ArenaSuffix), null, async (path, _, _) =>
        {
            var arena = await Task.Run(() => AgentArena.Load(range, ledger(), end));
            WrapExport.SavePng(WrappedExport.ArenaCard(arena, t, s), path);
        });
    }
}
