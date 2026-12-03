using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Toolbox.Remote;

/// <summary>
/// The log of clipboard sharing with remote desktops: what was offered,
/// taken and refused, each line with its time. It is there to find out
/// afterwards why a paste did not arrive, on a host nobody can reproduce
/// the fault on.
///
/// It holds no text from any clipboard, no name of a file, no size of
/// anything and no name of a host: a session is a number that starts over
/// with every launch. Every line is made of fixed words and counts
/// (<see cref="ClipboardSharing"/> and <see cref="RdpPane"/> write them).
///
/// The file is remote-desktop-clipboard.log beside the app's own log
/// (%LOCALAPPDATA%\Toolbox\logs; a run with TOOLBOX_LOG_PATH writes beside
/// that log instead). Past half a megabyte it becomes
/// remote-desktop-clipboard-previous.log and a new one is begun.
/// </summary>
internal sealed class ClipboardLog
{
    public const string FileName = "remote-desktop-clipboard.log";
    public const string PreviousName = "remote-desktop-clipboard-previous.log";

    /// <summary>The most one entry may hold of what it is handed.</summary>
    public const int LongestLine = 300;

    public static ClipboardLog Shared { get; } = new(Beside(AppPaths.LogPath));

    /// <summary>Where the clipboard's log is, given where the app's own log is: in the same folder.</summary>
    public static string Beside(string appLog) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(appLog)) ?? "", FileName);

    private readonly object gate = new();
    private readonly long maximumSize;
    private readonly Func<DateTime> now;
    private int sessions;

    public ClipboardLog(string path, long maximumSize = 512 * 1024, Func<DateTime>? now = null)
    {
        Path = path;
        this.maximumSize = maximumSize;
        this.now = now ?? (() => DateTime.Now);
    }

    public string Path { get; }

    private string PreviousPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path) ?? "", PreviousName);

    /// <summary>The number the next session's lines carry: 1 for the first of a launch.</summary>
    public int NewSession() => Interlocked.Increment(ref sessions);

    /// <summary>Adds a line for a session. One line each, whatever is handed in.</summary>
    public void Write(int session, string line)
    {
        var text = Log.OneLine(line);
        if (text.Length > LongestLine) text = text[..LongestLine];
        var entry = $"{now():yyyy-MM-dd HH:mm:ss.fff} s{session} {text}{Environment.NewLine}";
        lock (gate)
        {
            try
            {
                var directory = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var file = new FileInfo(Path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(entry) > maximumSize)
                {
                    File.Move(Path, PreviousPath, overwrite: true);
                }
                File.AppendAllText(Path, entry, Encoding.UTF8);
            }
            catch (Exception)
            {
                // A log that cannot be written must not get in a session's way.
            }
        }
    }

    /// <summary>
    /// View > Remote Desktop > Show Clipboard Log: the file in File Explorer,
    /// or its folder while nothing has been logged yet.
    /// </summary>
    public void Reveal()
    {
        try
        {
            var folder = System.IO.Path.GetDirectoryName(Path) ?? "";
            Directory.CreateDirectory(folder);
            var arguments = File.Exists(Path) ? $"/select,\"{Path}\"" : $"\"{folder}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false });
            Log.Info("remote desktop: the clipboard log was shown");
        }
        catch (Exception e)
        {
            Log.Warn($"remote desktop: the clipboard log could not be shown: {e.Message}");
        }
    }
}

/// <summary>
/// What sort of thing a clipboard holds, as far as the log says it: read
/// from the list of formats, never from what is in them.
/// </summary>
[Flags]
internal enum ClipboardKinds
{
    None = 0,
    Text = 1,
    Files = 2,
    Picture = 4,
    Other = 8,
}

internal static class ClipboardKindsExtensions
{
    /// <summary>In the log's words: "text", "files and a picture", "nothing".</summary>
    public static string Words(this ClipboardKinds kinds)
    {
        if (kinds == ClipboardKinds.None) return "nothing";
        var named = new List<string>();
        if (kinds.HasFlag(ClipboardKinds.Text)) named.Add("text");
        if (kinds.HasFlag(ClipboardKinds.Files)) named.Add("files");
        if (kinds.HasFlag(ClipboardKinds.Picture)) named.Add("a picture");
        return named.Count == 0 ? "something that is neither text, files nor a picture" : string.Join(" and ", named);
    }
}

/// <summary>This PC's clipboard, as much of it as the log needs: how often it changed, and what sort of thing is on it.</summary>
internal static class LocalClipboard
{
    private const uint Text = 1, Bitmap = 2, Dib = 8, UnicodeText = 13, FileDrop = 15, DibV5 = 17;

    /// <summary>Windows' own count of changes to the clipboard since the session began.</summary>
    public static uint Change => GetClipboardSequenceNumber();

    /// <summary>What is on it, by the formats it is offered in. The clipboard is not opened and nothing is read.</summary>
    public static ClipboardKinds Kinds()
    {
        if (CountClipboardFormats() == 0) return ClipboardKinds.None;
        var kinds = ClipboardKinds.None;
        if (IsClipboardFormatAvailable(UnicodeText) || IsClipboardFormatAvailable(Text)) kinds |= ClipboardKinds.Text;
        if (IsClipboardFormatAvailable(FileDrop)) kinds |= ClipboardKinds.Files;
        if (IsClipboardFormatAvailable(Dib) || IsClipboardFormatAvailable(DibV5) || IsClipboardFormatAvailable(Bitmap)) kinds |= ClipboardKinds.Picture;
        return kinds == ClipboardKinds.None ? ClipboardKinds.Other : kinds;
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern int CountClipboardFormats();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);
}

/// <summary>The Remote Desktop control's clipboard in manual mode, as <see cref="ClipboardSharing"/> uses it.</summary>
internal interface IClipboardChannel
{
    /// <summary>This PC's clipboard holds something the remote desktop has not been told about.</summary>
    bool HasLocalChanges { get; }

    /// <summary>Tells the remote desktop what this PC's clipboard holds (kinds of data, no content). Throws when the control refuses.</summary>
    void OfferLocal();

    /// <summary>Something was copied on the remote side that is not on this PC's clipboard yet.</summary>
    bool HasRemoteChanges { get; }

    /// <summary>Puts what was copied on the remote side on this PC's clipboard. Throws when the control refuses.</summary>
    void TakeRemote();
}

/// <summary>
/// What a remote desktop pane does about the clipboard, decided apart from
/// the control and from any window, and written to the clipboard's log.
///
/// The remote desktop is told what this PC's clipboard holds only while the
/// pane has the keyboard, so a session in the background learns nothing;
/// the control takes an offer back by itself as soon as the clipboard holds
/// something else. What was copied on the remote side reaches this PC's
/// clipboard while the pane has the keyboard, or just as it gives it up.
///
/// An offer or a taking the control refuses is tried again after 1, 2, 4, 8
/// and 16 seconds and every 30 seconds after that, for as long as there is
/// something to offer or take: it used to be tried again five times a
/// second, with a line in the log each time. A new copy starts over at once.
/// </summary>
internal sealed class ClipboardSharing
{
    /// <summary>How long to wait after the first, second, … refusal in a row. The last is used from then on.</summary>
    internal static readonly IReadOnlyList<TimeSpan> Waits =
        [.. new[] { 1, 2, 4, 8, 16, 30 }.Select(seconds => TimeSpan.FromSeconds(seconds))];

    private readonly Action<string> trace;
    private readonly Action<string> info;
    private readonly Action<string> warn;
    private readonly Func<TimeSpan> clock;

    private bool hadKeyboard;
    private bool notedOff;
    private uint? notedWaitingFor;
    private Retry offering;
    private Retry taking;

    /// <summary>Refusals in a row of one thing, and when it may be tried again.</summary>
    private struct Retry
    {
        public int Refusals;
        public TimeSpan NotBefore;
        public uint Change;
    }

    /// <param name="trace">A line for the clipboard's log: fixed words and counts only.</param>
    /// <param name="info">A line for the app's own log.</param>
    /// <param name="warn">What the control said when it refused, for the app's own log.</param>
    /// <param name="clock">Time that only goes forward (a stopwatch): this PC's clock does not.</param>
    public ClipboardSharing(Action<string> trace, Action<string> info, Action<string> warn, Func<TimeSpan> clock)
    {
        this.trace = trace;
        this.info = info;
        this.warn = warn;
        this.clock = clock;
    }

    /// <summary>
    /// One look at both clipboards (the pane takes one five times a second
    /// and whenever it is given the keyboard).
    /// </summary>
    /// <param name="channel">The control's clipboard for this session.</param>
    /// <param name="hasKeyboard">This pane is where typing goes.</param>
    /// <param name="sharing">View > Remote Desktop > Share Clipboard, as it is now.</param>
    /// <param name="change">Windows' count of changes to this PC's clipboard.</param>
    /// <param name="kinds">What sort of thing is on it, looked up only when a line is written.</param>
    public void Check(IClipboardChannel channel, bool hasKeyboard, bool sharing, uint change, Func<ClipboardKinds> kinds)
    {
        var had = hadKeyboard;
        hadKeyboard = hasKeyboard;
        if (hasKeyboard != had) trace(hasKeyboard ? "pane: has the keyboard" : "pane: gave up the keyboard");

        // Switched off while connected: nothing new goes either way.
        if (!sharing)
        {
            if (!notedOff) trace("sharing: switched off in the menu; nothing new goes either way");
            notedOff = true;
            return;
        }
        if (notedOff) trace("sharing: switched on again");
        notedOff = false;

        if (hasKeyboard)
        {
            if (channel.HasLocalChanges) Offer(channel, change, kinds);
            else if (channel.HasRemoteChanges) Take(channel, "remote desktop: something was copied there");
            return;
        }
        if (had && !channel.HasLocalChanges && channel.HasRemoteChanges)
        {
            // Copied in the session a moment before leaving it.
            Take(channel, "remote desktop: something was copied there as the pane gave up the keyboard");
        }
        else if (channel.HasLocalChanges && notedWaitingFor != change)
        {
            // Said once for each copy, not at every look.
            notedWaitingFor = change;
            trace($"this PC: change {change} holds {kinds().Words()}; not offered, the pane does not have the keyboard");
        }
    }

    /// <summary>The session is over: what was being tried again is forgotten.</summary>
    public void Reset()
    {
        hadKeyboard = false;
        notedOff = false;
        notedWaitingFor = null;
        offering = default;
        taking = default;
    }

    private void Offer(IClipboardChannel channel, uint change, Func<ClipboardKinds> kinds)
    {
        // Something new on the clipboard is not what was refused.
        if (offering.Refusals > 0 && offering.Change != change) offering = default;
        if (offering.Refusals > 0 && clock() < offering.NotBefore) return;
        try
        {
            channel.OfferLocal();
            trace($"this PC: change {change} holds {kinds().Words()}; offered to the remote desktop" +
                  (offering.Refusals > 0 ? $", after being refused {Times(offering.Refusals)}" : ""));
            info("clipboard offered");
            offering = default;
        }
        catch (Exception e)
        {
            var wait = Refused(ref offering, change);
            trace($"this PC: change {change} holds {kinds().Words()}; the Remote Desktop control refused the offer " +
                  $"({Code(e)}), {Times(offering.Refusals)} now; again in {wait.TotalSeconds:0} s");
            warn(e.Message);
        }
    }

    private void Take(IClipboardChannel channel, string what)
    {
        if (taking.Refusals > 0 && clock() < taking.NotBefore) return;
        try
        {
            channel.TakeRemote();
            trace($"{what}; it is on this PC's clipboard now" + (taking.Refusals > 0 ? $", after being refused {Times(taking.Refusals)}" : ""));
            info("clipboard taken from the remote desktop");
            taking = default;
        }
        catch (Exception e)
        {
            var wait = Refused(ref taking, 0);
            trace($"{what}; the Remote Desktop control refused to hand it over ({Code(e)}), " +
                  $"{Times(taking.Refusals)} now; again in {wait.TotalSeconds:0} s");
            warn(e.Message);
        }
    }

    private TimeSpan Refused(ref Retry retry, uint change)
    {
        retry.Refusals++;
        retry.Change = change;
        var wait = Waits[Math.Min(retry.Refusals, Waits.Count) - 1];
        retry.NotBefore = clock() + wait;
        return wait;
    }

    private static string Times(int count) => count == 1 ? "once" : $"{count} times";

    /// <summary>What the control answered, as a number: its words may be anything.</summary>
    private static string Code(Exception e) => $"code 0x{e.HResult:X8}";
}
