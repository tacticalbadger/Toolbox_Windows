using System.IO;
using System.Runtime.InteropServices;
using Toolbox.Remote;

namespace Toolbox.Tests;

/// <summary>
/// When a remote desktop is told about this PC's clipboard, what happens
/// when the Remote Desktop control refuses, and what the clipboard's log
/// says of it (ClipboardSharing, ClipboardLog).
/// </summary>
public class ClipboardSharingTests
{
    /// <summary>The control's clipboard, played by the test.</summary>
    private sealed class Channel : IClipboardChannel
    {
        public bool HasLocalChanges { get; set; }

        public bool HasRemoteChanges { get; set; }

        /// <summary>How many more offers (or takings) the control refuses.</summary>
        public int Refusing { get; set; }

        public int Offers { get; private set; }

        public int Takings { get; private set; }

        public void OfferLocal()
        {
            if (Refusing > 0)
            {
                Refusing--;
                throw new COMException("The clipboard of SERVER-NAME is busy with secret.txt", unchecked((int)0x80004005));
            }
            Offers++;
            HasLocalChanges = false;
        }

        public void TakeRemote()
        {
            if (Refusing > 0)
            {
                Refusing--;
                throw new COMException("busy", unchecked((int)0x8000FFFF));
            }
            Takings++;
            HasRemoteChanges = false;
        }
    }

    private sealed class Rig
    {
        public Channel Channel { get; } = new();

        public List<string> Trace { get; } = [];

        public List<string> Info { get; } = [];

        public List<string> Warnings { get; } = [];

        public TimeSpan Now { get; set; }

        public uint Change { get; set; } = 7;

        public ClipboardKinds Kinds { get; set; } = ClipboardKinds.Text;

        public ClipboardSharing Sharing { get; }

        public Rig() => Sharing = new ClipboardSharing(Trace.Add, Info.Add, Warnings.Add, () => Now);

        public void Look(bool keyboard, bool sharing = true) => Sharing.Check(Channel, keyboard, sharing, Change, () => Kinds);

        public void After(double seconds) => Now += TimeSpan.FromSeconds(seconds);
    }

    [Fact]
    public void WhatWasCopiedHereIsOfferedOnlyWhileThePaneHasTheKeyboard()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;

        rig.Look(keyboard: false);
        rig.Look(keyboard: false);
        Assert.Equal(0, rig.Channel.Offers); // a session in the background learns nothing
        Assert.Equal(["this PC: change 7 holds text; not offered, the pane does not have the keyboard"], rig.Trace); // said once

        rig.Look(keyboard: true);
        Assert.Equal(1, rig.Channel.Offers);
        Assert.Equal(["clipboard offered"], rig.Info);
        Assert.Equal(
            ["pane: has the keyboard", "this PC: change 7 holds text; offered to the remote desktop"],
            rig.Trace.Skip(1));

        // Nothing new: nothing more is offered or written, however often it is looked at.
        var lines = rig.Trace.Count;
        for (var look = 0; look < 20; look++) rig.Look(keyboard: true);
        Assert.Equal(1, rig.Channel.Offers);
        Assert.Equal(lines, rig.Trace.Count);
    }

    [Fact]
    public void ACopyInTheBackgroundIsNotedOnceForEachCopy()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Look(keyboard: false);
        rig.Look(keyboard: false);
        rig.Change = 8;
        rig.Kinds = ClipboardKinds.Files;
        rig.Look(keyboard: false);
        rig.Look(keyboard: false);

        Assert.Equal(
            [
                "this PC: change 7 holds text; not offered, the pane does not have the keyboard",
                "this PC: change 8 holds files; not offered, the pane does not have the keyboard",
            ],
            rig.Trace);
    }

    [Fact]
    public void WhatWasCopiedThereIsTakenWithTheKeyboardOrJustAsItIsGivenUp()
    {
        var rig = new Rig();
        rig.Look(keyboard: true);
        rig.Channel.HasRemoteChanges = true;
        rig.Look(keyboard: true);
        Assert.Equal(1, rig.Channel.Takings);
        Assert.Equal(["clipboard taken from the remote desktop"], rig.Info);
        Assert.Equal("remote desktop: something was copied there; it is on this PC's clipboard now", rig.Trace[^1]);

        // Copied a moment before clicking somewhere else: still taken, at the look that sees the keyboard gone.
        rig.Channel.HasRemoteChanges = true;
        rig.Look(keyboard: false);
        Assert.Equal(2, rig.Channel.Takings);
        Assert.Equal(
            ["pane: gave up the keyboard", "remote desktop: something was copied there as the pane gave up the keyboard; it is on this PC's clipboard now"],
            rig.Trace.TakeLast(2));

        // Later, in the background, nothing is taken.
        rig.Channel.HasRemoteChanges = true;
        rig.Look(keyboard: false);
        rig.Look(keyboard: false);
        Assert.Equal(2, rig.Channel.Takings);
    }

    [Fact]
    public void ThisPcsClipboardGoesFirstWhenBothHaveSomethingNew()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Channel.HasRemoteChanges = true;

        rig.Look(keyboard: true);
        Assert.Equal((1, 0), (rig.Channel.Offers, rig.Channel.Takings));

        // And as the keyboard goes, nothing of the remote's is taken over a copy made here that was not offered yet.
        rig.Channel.HasLocalChanges = true;
        rig.Look(keyboard: false);
        Assert.Equal(0, rig.Channel.Takings);
    }

    [Fact]
    public void SwitchedOffInTheMenuNothingNewGoesEitherWay()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Channel.HasRemoteChanges = true;

        rig.Look(keyboard: true, sharing: false);
        rig.Look(keyboard: true, sharing: false);
        Assert.Equal((0, 0), (rig.Channel.Offers, rig.Channel.Takings));
        Assert.Equal(["pane: has the keyboard", "sharing: switched off in the menu; nothing new goes either way"], rig.Trace);

        rig.Look(keyboard: true);
        Assert.Equal(1, rig.Channel.Offers);
        Assert.Equal("sharing: switched on again", rig.Trace[2]);
    }

    [Fact]
    public void ARefusedOfferIsTriedAgainLaterAndLaterAndNotFiveTimesASecond()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Channel.Refusing = int.MaxValue;
        rig.Look(keyboard: true);
        Assert.Single(rig.Warnings);

        // Looked at every 200 ms for two minutes: tried again after 1, 2, 4, 8 and 16 s, then every 30 s.
        var tried = new List<double>();
        for (var tick = 1; tick <= 600; tick++)
        {
            rig.After(0.2);
            var before = rig.Warnings.Count;
            rig.Look(keyboard: true);
            if (rig.Warnings.Count > before) tried.Add(Math.Round(rig.Now.TotalSeconds));
        }
        Assert.Equal([1, 3, 7, 15, 31, 61, 91], tried);
        Assert.Equal(0, rig.Channel.Offers);
        Assert.Equal(
            "this PC: change 7 holds text; the Remote Desktop control refused the offer (code 0x80004005), once now; again in 1 s",
            rig.Trace[1]);
        Assert.Equal(
            "this PC: change 7 holds text; the Remote Desktop control refused the offer (code 0x80004005), 8 times now; again in 30 s",
            rig.Trace[^1]);

        // Taken at last, the log says after how many.
        rig.Channel.Refusing = 0;
        rig.After(30);
        rig.Look(keyboard: true);
        Assert.Equal(1, rig.Channel.Offers);
        Assert.Equal("this PC: change 7 holds text; offered to the remote desktop, after being refused 8 times", rig.Trace[^1]);

        // And the next refusal starts from one second again.
        rig.Channel.HasLocalChanges = true;
        rig.Channel.Refusing = 1;
        rig.Look(keyboard: true);
        Assert.EndsWith("once now; again in 1 s", rig.Trace[^1]);
    }

    [Fact]
    public void SomethingNewOnTheClipboardIsOfferedAtOnceWhateverWasRefusedBefore()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Channel.Refusing = 3;
        rig.Look(keyboard: true);
        rig.After(1);
        rig.Look(keyboard: true);
        rig.After(2);
        rig.Look(keyboard: true);
        Assert.Equal(3, rig.Warnings.Count); // the next try would be four seconds away

        rig.Change = 8;
        rig.After(0.2);
        rig.Look(keyboard: true);

        Assert.Equal(1, rig.Channel.Offers);
        Assert.Equal("this PC: change 8 holds text; offered to the remote desktop", rig.Trace[^1]);
    }

    [Fact]
    public void ARefusedTakingBacksOffTheSameWay()
    {
        var rig = new Rig();
        rig.Look(keyboard: true);
        rig.Channel.HasRemoteChanges = true;
        rig.Channel.Refusing = 2;

        rig.Look(keyboard: true);
        rig.After(0.4);
        rig.Look(keyboard: true); // too soon: not tried
        Assert.Single(rig.Warnings);
        rig.After(0.6);
        rig.Look(keyboard: true); // a second after the first: refused again
        Assert.Equal(2, rig.Warnings.Count);
        rig.After(2);
        rig.Look(keyboard: true);

        Assert.Equal(1, rig.Channel.Takings);
        Assert.Equal(
            "remote desktop: something was copied there; the Remote Desktop control refused to hand it over (code 0x8000FFFF), once now; again in 1 s",
            rig.Trace[1]);
        Assert.Equal("remote desktop: something was copied there; it is on this PC's clipboard now, after being refused 2 times", rig.Trace[^1]);
    }

    [Fact]
    public void ANewSessionStartsWithNothingRemembered()
    {
        var rig = new Rig();
        rig.Channel.HasLocalChanges = true;
        rig.Channel.Refusing = 1;
        rig.Look(keyboard: true);

        rig.Sharing.Reset();
        rig.Look(keyboard: true);

        Assert.Equal(1, rig.Channel.Offers); // not held back by the last session's refusal
        Assert.Equal("pane: has the keyboard", rig.Trace[^2]); // and the keyboard is said again
    }

    [Fact]
    public void TheLogSaysWhatHappenedAndNothingOfWhatWasCopied()
    {
        // A whole exchange, word for word: change the wording here and in ClipboardSharing together.
        var rig = new Rig { Kinds = ClipboardKinds.Text | ClipboardKinds.Picture };
        rig.Channel.HasLocalChanges = true;
        rig.Channel.Refusing = 1;
        rig.Look(keyboard: false);
        rig.Look(keyboard: true);
        rig.After(1);
        rig.Look(keyboard: true);
        rig.Channel.HasRemoteChanges = true;
        rig.Look(keyboard: true);
        rig.Look(keyboard: false, sharing: false);

        Assert.Equal(
            [
                "this PC: change 7 holds text and a picture; not offered, the pane does not have the keyboard",
                "pane: has the keyboard",
                "this PC: change 7 holds text and a picture; the Remote Desktop control refused the offer (code 0x80004005), once now; again in 1 s",
                "this PC: change 7 holds text and a picture; offered to the remote desktop, after being refused once",
                "remote desktop: something was copied there; it is on this PC's clipboard now",
                "pane: gave up the keyboard",
                "sharing: switched off in the menu; nothing new goes either way",
            ],
            rig.Trace);

        // What the control said when it refused named a host and a file. Its
        // words go to the app's own log, as before; the clipboard's log gets a number.
        Assert.Contains("SERVER-NAME", rig.Warnings[0]);
        Assert.DoesNotContain(rig.Trace, line => line.Contains("SERVER-NAME") || line.Contains("secret.txt") || line.Contains("busy"));
    }

    [Theory]
    [InlineData((int)ClipboardKinds.None, "nothing")]
    [InlineData((int)ClipboardKinds.Text, "text")]
    [InlineData((int)ClipboardKinds.Files, "files")]
    [InlineData((int)ClipboardKinds.Picture, "a picture")]
    [InlineData((int)(ClipboardKinds.Text | ClipboardKinds.Files | ClipboardKinds.Picture), "text and files and a picture")]
    [InlineData((int)ClipboardKinds.Other, "something that is neither text, files nor a picture")]
    public void WhatAClipboardHoldsIsSaidInAFewFixedWords(int kinds, string words)
    {
        Assert.Equal(words, ((ClipboardKinds)kinds).Words());
    }

    [Fact]
    public void ThisPcsClipboardIsAskedWhatSortOfThingItHoldsWithoutBeingRead()
    {
        // Whatever is on the clipboard of the machine the tests run on: a
        // count that does not go backwards, and one of the known answers.
        var before = LocalClipboard.Change;
        var kinds = LocalClipboard.Kinds();
        Assert.True(LocalClipboard.Change >= before);
        Assert.False(string.IsNullOrEmpty(kinds.Words()));
    }
}

/// <summary>The clipboard log's file.</summary>
public sealed class ClipboardLogTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "toolbox-clipboard-log-" + Guid.NewGuid().ToString("N"));

    private string File => Path.Combine(folder, "logs", ClipboardLog.FileName);

    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void ALineHasItsTimeAndItsSessionsNumber()
    {
        var log = new ClipboardLog(File, now: () => new DateTime(2026, 12, 3, 9, 5, 7, 42));
        var first = log.NewSession();
        var second = log.NewSession();
        Assert.Equal((1, 2), (first, second)); // counted from one at every launch: a number, not a host

        log.Write(first, "session: connecting; clipboard sharing is off");
        log.Write(second, "pane: has the keyboard");

        Assert.Equal(
            [
                "2026-12-03 09:05:07.042 s1 session: connecting; clipboard sharing is off",
                "2026-12-03 09:05:07.042 s2 pane: has the keyboard",
            ],
            System.IO.File.ReadAllLines(File));
    }

    [Fact]
    public void AnEntryIsOneLineAndNotLongerThanAnEntryMayBe()
    {
        var log = new ClipboardLog(File);
        log.Write(1, "first\r\n2026-12-03 09:05:07.042 s9 made up");
        log.Write(1, new string('x', 2000));

        var lines = System.IO.File.ReadAllLines(File);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith(@"s1 first\r\n2026-12-03 09:05:07.042 s9 made up", lines[0]);
        Assert.EndsWith(" s1 " + new string('x', ClipboardLog.LongestLine), lines[1]);
    }

    [Fact]
    public void PastItsSizeTheFileBecomesThePreviousOneAndANewOneIsBegun()
    {
        var log = new ClipboardLog(File, maximumSize: 400);
        for (var line = 0; line < 12; line++) log.Write(1, $"line {line} " + new string('.', 60));

        var previous = Path.Combine(folder, "logs", ClipboardLog.PreviousName);
        Assert.True(System.IO.File.Exists(previous));
        Assert.True(new FileInfo(File).Length <= 400);
        Assert.True(new FileInfo(previous).Length <= 400);
        // The newest line is in the new file, and only one earlier file is kept.
        Assert.Contains("line 11 ", System.IO.File.ReadAllText(File));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "logs")).Length);
    }

    [Fact]
    public void ALogThatCannotBeWrittenIsNoReasonToFail()
    {
        // A folder where the file should be.
        Directory.CreateDirectory(File);
        new ClipboardLog(File).Write(1, "pane: has the keyboard");
    }

    [Fact]
    public void TheAppsOwnLogAndTheClipboardsAreSideBySide()
    {
        // Wherever a run keeps its log (the fixture names its own), the clipboard's is next to it.
        var appLog = Path.Combine(folder, "e2e", "toolbox.log");
        Assert.Equal(Path.Combine(folder, "e2e", "remote-desktop-clipboard.log"), ClipboardLog.Beside(appLog));
    }
}
