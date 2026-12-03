using System.Runtime.InteropServices;

namespace Toolbox.Support;

/// <summary>
/// Telling Windows that the program file is a new one.
///
/// Windows draws a shortcut with the icon of the program it starts: the
/// Start menu entry, a pinned taskbar button, a shortcut on the desktop. It
/// takes that picture once and does not look again when the program file is
/// replaced where it stands, which is what an update does. Measured on
/// 2026-12-03, with a shortcut in an open File Explorer window and its
/// program swapped as <see cref="UpdateInstaller.Replace"/> swaps it: the
/// shortcut kept the old icon; told that the program file had changed, it
/// still kept it; told what is sent here, it showed the new one.
///
/// This matters for one update above all, the one to 0.4.1: every version
/// before it went out with no icon, and their shortcuts would have gone on
/// showing the blank one Windows gives such a program.
/// </summary>
internal static class ShellIcons
{
    /// <summary>
    /// SHCNE_ASSOCCHANGED: by its name, that a kind of file is opened by
    /// another program now. What it does is make every view of files draw
    /// its icons afresh, and it is what an installer sends for the same
    /// reason. The screen's icons blink once.
    /// </summary>
    private const int AssociationChanged = 0x08000000;

    /// <summary>SHCNF_IDLIST, as that event requires, with SHCNF_FLUSHNOWAIT:
    /// sent on now and not waited for. The copy that installs an update is
    /// gone a moment later, and what it left unsent would go with it.</summary>
    private const uint IdListSentNow = 0x0000 | 0x3000;

    /// <summary>After an update has replaced the program file. Never the reason an update fails.</summary>
    public static void ProgramReplaced()
    {
        try
        {
            SHChangeNotify(AssociationChanged, IdListSentNow, IntPtr.Zero, IntPtr.Zero);
            Log.Info("updates: told Windows to draw the program's icon afresh");
        }
        catch (Exception e)
        {
            Log.Warn($"updates: Windows could not be told to draw the program's icon afresh: {e.Message}");
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr first, IntPtr second);
}
