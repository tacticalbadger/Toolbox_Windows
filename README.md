# Toolbox for Windows

A client for the servers you touch every day: SSH sessions in tabs and
split panes (the part Termius gets right), plus RDP and file
transfer with a credential vault, identities and 1Password and Active
Directory sync (the part Royal TS gets right). Rust for the connection
engine, C# and WPF for the app.

This is the Windows port of the macOS Toolbox app
(https://github.com/tacticalbadger/Toolbox). **The port is in progress**: see
"What works" and "Not there yet" below. The Mac app is preserved in this
repository's history (commit `3462de1`) as the reference for the port.
`CLAUDE.md` holds the decisions, machine setup and current state.

**Version numbers are the Mac app's since 0.6.3**: a Windows release has
the number of the Mac release it matches. Until then the two were
numbered apart, which is why 0.5.0 here is followed by 0.6.3.

## Download

The latest build is on the
[Releases page](https://github.com/tacticalbadger/Toolbox_Windows/releases/latest):
take the files for your PC (`win-x64` for most, `win-arm64` for Windows
on ARM).

- **The installer**, `Toolbox-<version>-win-<arch>-setup.exe`: run it. It
  installs for your Windows account only, asks for no administrator, puts
  Toolbox in the Start menu, and is removed again under Settings ▸ Apps ▸
  Installed apps.
- **The disc image**, `Toolbox-<version>-win-<arch>.iso`: double-click it
  and Windows opens it as a disc holding that installer and a `Toolbox`
  folder. Run the installer, or copy the folder to a place of your own
  (for example `%LOCALAPPDATA%\Programs`) and run `Toolbox.exe` from the
  copy.
- The `.zip` is the same folder again; it is what a copy of Toolbox
  downloads when it updates itself.

The builds are not code-signed yet, so Windows asks before the first
run: More info ▸ Run anyway.

That is the last download by hand: Toolbox looks for a new version once
a day and under Help ▸ Check for Updates…, shows what changed, and
installs it when you agree (see "Updates" below). An installed copy and
a copied folder update themselves the same way.

## Layout

```
core/     Rust crate toolbox-core: SSH (russh), SFTP, FTP/FTPS, the vault,
          1Password and Active Directory providers, the connection store.
          Exposed to C# through UniFFI.
app/      C# WPF application (.NET 10): workspaces and panes, SSH terminal
          (xterm.js in WebView2), local terminals (a window of Windows
          Terminal in a pane), RDP (Microsoft's mstscax control), file
          browser, sidebar tree, editors, vault key and owner check,
          updates. app\Toolbox\Icon holds the icon: the Mac app's picture
          and the .ico made from it.
tools/    build.ps1, publish.ps1, update-key.ps1, make-icon.ps1 and the
          end-to-end harness (tools\e2e).
docs/     Security review, release notes and Royal TS reference material.
```

## Dependencies

| What | Version known to work | Install |
|---|---|---|
| Windows 11 (ARM64 or x64) | 10.0.26100 | |
| Git | 2.56 | `winget install Git.Git` |
| Rust (rustup, stable) | 1.100 | `winget install Rustlang.Rustup` |
| Visual Studio 2022 Build Tools, C++ workload | 17.14 (MSVC 14.44) | `winget install Microsoft.VisualStudio.2022.BuildTools` with the `VCTools` workload |
| .NET SDK | 10.0 | `winget install Microsoft.DotNet.SDK.10` |
| LLVM (clang) and CMake | 23 / 4.4 | `winget install LLVM.LLVM Kitware.CMake` (required on ARM64 by the crypto crates behind russh) |
| uniffi-bindgen-cs | v0.12.0+v0.32.0 | `cargo install uniffi-bindgen-cs --git https://github.com/NordSecurity/uniffi-bindgen-cs --tag v0.12.0+v0.32.0` |
| Inno Setup (only for `package`) | 7.1.1 | `winget install --id JRSoftware.InnoSetup.7 -e --custom /CURRENTUSER` (no administrator needed) |
| WebView2 Runtime | any current | part of Windows 11 |

Fetched on first build (network needed once): Rust crates from crates.io,
NuGet packages from nuget.org (WebView2 SDK, Windows SDK projection), and
xterm.js with four addons (fit, web links, WebGL, search) from the npm
registry, pinned by version and SHA-512 in `tools\build.ps1`.

Optional: 1Password CLI (`winget install AgileBits.1Password.CLI`, then
enable CLI integration in the 1Password app) for 1Password providers and
credentials. Windows Terminal for local terminals (part of Windows 11; in
the Microsoft Store for Windows 10).

## Build

```powershell
tools\build.ps1                  # core, terminal assets and app, for this machine's architecture
tools\build.ps1 run              # start build\app\win-<arch>\Toolbox.exe
tools\build.ps1 test             # Rust tests (in-process SSH, SFTP and FTP servers), then the app's unit tests
tools\build.ps1 app -Restart     # rebuild the app and relaunch it
tools\build.ps1 core app -Arch x64
tools\build.ps1 clean
```

Targets: `core` (Rust → `toolbox_core.dll` + generated C# bindings),
`assets` (xterm.js), `app` (WPF app), `test`, `run`, `package`, `feed`,
`clean`. Run `core`
again after any change to the Rust API: the bindings and the DLL are
generated, not in git. `app` will not overwrite a build that is running
unless `-Restart` is given.

Your connections, credentials, vault and settings live in
`%APPDATA%\Toolbox`; the log and the terminal's browser profile in
`%LOCALAPPDATA%\Toolbox`. Nothing is synced by git.

## Sharing builds with the team

```powershell
Set-Content VERSION 0.3.1                  # when the version should change
tools\build.ps1 core assets package        # build\release\Toolbox-<version>-win-arm64: -setup.exe, .iso and .zip (on an ARM64 PC)
tools\build.ps1 core package -Arch x64     # ...-win-x64; cross-compiles, no extra tools needed
tools\build.ps1 feed                       # update.json and its signature: what installed copies read
tools\e2e\check-disc.ps1                   # the disc image opened as a drive, the app started from it (-Arch x64 for the other)
tools\e2e\check-installer.ps1              # the installer run for real: install, self-update, uninstall (-Arch x64 likewise; -Twin where Toolbox is installed)
tools\publish.ps1                          # GitHub Release v<version> with all of them, SHA256SUMS and the feed
tools\e2e\check-published-update.ps1 -From <previous version>   # afterwards: that release takes the new one from GitHub
```

A package is a folder with everything inside, the .NET runtime included,
handed out three ways: an installer (made with Inno Setup from
`tools\installer\Toolbox.iss`), a disc image holding that installer and
the folder (made with what Windows has for writing discs), and a zip for
copies that update themselves. The installer is per user and needs no
administrator, because the app replaces its own files when it updates
and so has to live where its user may write; that is also why it is not
an MSI. The build number is the commit count, and `publish.ps1` insists
that the packages were built from the current commit and that the commit
is pushed, so commit and push first, then package, then publish. It
writes the release notes: the standard install text plus the bullets in
`docs\release-notes\<version>.md` if that file exists (the same bullets
are what the update window shows). `-Replace` re-uploads an existing
release's files, `-DryRun` shows what would be sent. No GitHub CLI is
needed; the script uses the credential Git already has for the
repository.

Publishing is the moment installed copies start being offered the
version. `feed` needs both packages and the update key, and `publish.ps1`
refuses to go on without a feed that describes exactly the files it is
about to upload and carries the key's signature: a release without one
would silently stop updates for everyone until the next release.

**The update key.** Updates are signed with one ECDSA P-256 key. Its
public half is in the app (`app\Toolbox\Support\Updates.cs`); its private
half is in the Windows key store of the account releases are made from,
under the name "Toolbox Update Key", and nowhere else: not in a file, not
in the repository. `tools\update-key.ps1` is how it is handled:

```powershell
tools\update-key.ps1 check                 # is the key in this account the one the app trusts?
tools\update-key.ps1 export -To key.txt    # the private half, for a password manager; delete the file afterwards
tools\update-key.ps1 import -From key.txt  # on another PC that should make releases
```

Keep a copy in a password manager. Whoever has the key can make every
installed copy install anything; and without it no update can be made
that installed copies accept: there is no second way in, so a lost key
means everyone downloads the next version by hand.

Releases on this repository are immutable: once one is published, GitHub
accepts no change to its files, and its version number cannot be used for
another release. `publish.ps1` attaches the files to a draft and
publishes last, so test the packages and read the dry run first. (0.2.0
was published without files before the script did it in that order, and
stays empty; 0.2.1 is the same app.)

Build the core with `tools\build.ps1 core`, not a bare `cargo build`:
the script rewrites the source paths compilers leave in the DLL, which
would otherwise carry your account name to everyone who downloads the
package. `package` refuses a build that still has them.

**The icon** is the Mac app's. Its picture, as the Mac repository keeps
it (1024 pixels square), is `app\Toolbox\Icon\AppIcon-1024.png`, and
`tools\make-icon.ps1` makes `Toolbox.ico` from it: the blue tile alone,
without the clear margin a Mac icon stands in, at the ten sizes Windows
asks for (`-Sheet <png>` shows them all). Both files are in the
repository, so a build does not need the script. The program file, its
windows, the installer and the uninstaller carry it; `package` refuses a
`Toolbox.exe` without an icon, which is how every version before 0.4.1
went out.

Still to do here: a code-signing certificate. Until then every
recipient sees the SmartScreen warning once, for the installer as for
the app.

## What works

- A workspace window with the connections in a sidebar and the sessions
  beside it, every session a tab: SSH terminals, remote desktops, file
  browsers and terminals on this PC. The tab is all there is above a
  session, and the one handle it has. A session that you end (signing out
  of a remote desktop, logging out of a shell) closes its tab by itself.
  Any other end leaves the tab where it is, with the reason in the
  session: a connection that failed or was lost, and a remote desktop that
  its host ended (a time limit, another connection taking the session
  over, an administrator, Disconnect chosen in the session).
- Sessions side by side, for a wide screen: drag a tab onto the left,
  right, top or bottom of what is showing and the window splits there,
  with that session in the new pane. Every pane has tabs of its own, so
  three panes across a wide screen can each hold several sessions. Drag a
  tab onto another pane's tabs or its middle to move it there, and along
  its own strip to put it elsewhere. A connection dragged out of the
  sidebar lands the same way: on an edge in a new pane, anywhere else as a
  tab of that pane. The part of the pane a drop would take is shown while
  you drag, and the tab's name follows the mouse. A pane whose last tab is
  closed or dragged away closes, and the others take its room; panes that
  share the room evenly go on doing so when one is added (three across
  are thirds), and a divider you have dragged keeps its place. Without the
  mouse: Pane ▸ Move Tab to New Pane on the Right (Ctrl+Shift+M) and
  Below, also in a tab's menu, and Split Right and Split Down, which make
  an empty pane for the next session or a dragged tab (whatever is
  dropped on an empty pane, anywhere on it, goes into it). Sessions
  follow their pane: terminals reflow and remote desktops are asked for
  the new pixel size, the ones behind another tab too. On a laptop none
  of this is in the way: one pane, a row of tabs.
- A new session opens as a tab of the pane that has the focus, at the end
  of its strip, named after the session. Which pane that is shows in its
  strip: the tab showing there is underlined. The dot on a tab is green
  while its session runs and orange when it is over and waits to be
  reconnected, which is how a session that dropped behind another tab
  shows. Click a tab to show it, or use Window ▸ Show Next Tab and Show
  Previous Tab (Ctrl+Tab, Ctrl+Shift+Tab) for the tabs of the pane in
  focus and Ctrl+Shift+] and Ctrl+Shift+[ to go from pane to pane; with
  more tabs than fit, the strip scrolls and a button at its end lists
  them all. Close a tab with its ×, the middle mouse button or
  Ctrl+Shift+W, after a question when that interrupts something; File ▸
  Close Pane (Alt+Shift+W) closes a pane with all its tabs. Double-click
  a tab (or press Ctrl+Alt+R) to give it a name of your own; an empty
  name goes back to the automatic one.
- A search field at the right end of the toolbar filters the connections
  by name, host, user or folder, as the filter above the sidebar does: the
  two are one filter and show the same text. View ▸ Search Connections
  (Alt+Shift+F) puts the keyboard in it. Return or the down arrow in
  either field goes on into the list with the first connection found
  selected, and Return there opens it; Escape empties the field.
- A second workspace is yours to ask for: File ▸ New Workspace
  (Alt+Shift+N) opens another window with a sidebar and panes of its own.
  A tab moves from one workspace to another when it is dragged onto a pane
  or a strip of the other, or with Move to Workspace in the tab's menu.
  Closing a window ends its sessions, after a question when that
  interrupts something; the app ends with its last window, and File ▸
  Exit closes them all at once.
- Reconnect: right-click a session's tab and choose Reconnect, or Pane ▸
  Reconnect (Alt+Shift+R). Once a session is over, a right-click anywhere
  in it brings up the same menu, and the session says so. It is connected
  again where it is, in the same tab, by the connection as it is saved
  now and with credentials found again as on a first connect. It also
  works on a session that is running: a remote desktop whose host has
  locked is back at the desktop without the password typed at its lock
  screen, since a new connection signs in. A terminal keeps what was on
  screen and its scrollback (a running shell is ended, after a question);
  a file browser comes back in the folder it was showing. Not for
  terminals on this PC.
- A tab dragged out of the app's windows altogether (or sent out with
  Move Tab to New Window, in the tab's menu and the Window menu) is a
  window of that session only: the title bar with its three buttons, the
  tab, and the session. No menu, no sidebar, no toolbar. The window it
  came from keeps everything, and the session goes on running through the
  move. Drag the tab back onto a workspace, or use Move Window Back to
  Tabs in the tab's menu (Window ▸ Move Windows Back to Tabs brings back
  every such window at once), and it is a tab there again. Show Sidebar in
  the tab's menu (or Ctrl+Shift+B) makes the window a whole workspace
  where it is, as does a second tab dropped on it. The shortcuts work in
  such a window; a session opened while one is in front goes to the
  workspace window, not into this one, and the window closes when its
  session does. A tab let go anywhere inside one of the app's windows
  never becomes a window by accident.
- SSH terminals (xterm.js in WebView2) with six themes and text-size
  shortcuts, known_hosts shared with Windows OpenSSH, key files (with a
  passphrase prompt), private keys from the vault or 1Password, and the
  SSH agent pipe (Windows OpenSSH or 1Password). Edit ▸ Find
  (Ctrl+Shift+F) searches the text of a terminal, including what has
  scrolled out of view; Enter and Shift+Enter (or F3 and Shift+F3) step
  through the matches.
- Local terminals: File ▸ New Local Terminal (Ctrl+Alt+T, or the toolbar
  button) puts a window of your own Windows Terminal in a tab, with your
  default profile; New Local Terminal With lists your other profiles. It
  is Windows Terminal itself, so its colours, fonts and key bindings are
  the ones you set there, and the app's themes, text size and find bar do
  not apply to it (Terminal has its own find on Ctrl+Shift+F). The tab
  carries the window's title. Closing an idle shell asks nothing; one that
  is running a program names it first. While a local terminal has the
  keyboard every key goes to Windows Terminal, the app's shortcuts
  included: click another pane or the sidebar to get them back.
- RDP through Microsoft's own client control: NLA, the usual certificate
  warning when a server cannot be verified, and the host's modern
  graphics (the graphics pipeline with H.264 when the host offers it,
  decoded by the graphics card). The desktop follows the pane's size in
  real pixels and is shown pixel for pixel. While a window edge or a
  divider is dragged the picture is kept (shrunk to fit when the pane gets
  smaller) and the host is asked for the new size when you let go. The
  cursor takes the shape the remote desktop gives its pointer (two arrows
  at the edge of a window, a bar over text), and Ctrl+C, Ctrl+V and the
  rest reach it as the keys they are: both are the control's own doing.
- The clipboard is shared with remote desktops: text and files, in both
  directions. This PC's clipboard is offered to a remote desktop only
  while its pane is the one you are working in; `docs/SECURITY-REVIEW.md`
  says exactly what a host can and cannot get at. An offer the Remote
  Desktop control refuses is made again after 1, 2, 4, 8 and 16 seconds
  and every half minute after that; a new copy is offered at once.
- View ▸ Remote Desktop has two switches for every RDP connection, both
  applied when a session connects: Fast Graphics (off decodes and draws
  in software, for a PC whose picture comes out garbled or black) and
  Share Clipboard. Show Clipboard Log, in the same menu, opens File
  Explorer on the record the app keeps of clipboard sharing: what was
  offered, taken and refused, and whether the pane had the keyboard, with
  times, in `%LOCALAPPDATA%\Toolbox\logs\remote-desktop-clipboard.log`.
  It is for finding out why a paste did not arrive, and holds nothing of
  what was copied: no text, no file name, no size, no host name.
- File Transfer connections over SFTP, FTP over TLS (explicit FTPS) or
  plain FTP: navigate, upload, download with progress, new folder, rename,
  delete. An FTPS server with an untrusted certificate asks first; plain
  FTP is labelled as unencrypted. Any SSH connection can open the same
  browser over SFTP.
- A sidebar tree like Royal TS: folders (nest with `/`), providers as
  folders in place with what they generate underneath, drag and drop
  between folders, and context menus on every node. The filter field
  above it narrows the whole tree. Which folders are open is remembered,
  also across renaming or moving them. Only the rows on screen are built,
  so a tree of a few thousand computers stays quick to filter.
- Credentials: kept encrypted in the local vault, fetched from 1Password
  when used, or asked for. A connection can pick a credential (the picker
  groups vault, 1Password and ask-each-time entries and has a search
  field: type part of a name, username or folder and everything else is
  hidden), carry its own username and password (stored in the vault), or
  use its folder's
  credential (right-click a folder ▸ Set Credential…; nearest folder wins;
  such folders show a key badge).
- A password you typed in can be looked at again. In the editors a stored
  password is a row of dots with an eye beside it: of a vault credential
  (and its key passphrase), of a connection with its own username and
  password, whatever its type, and of an account typed into an Active
  Directory provider. The eye shows it, and Windows confirms it is you
  first, every time, also when the vault is already open; hiding it puts
  it away again. A stored private key is not shown, and a credential kept
  in 1Password has nothing here to show.
- Providers: 1Password items become credentials through the `op` CLI;
  Active Directory computers become connections (Windows → RDP, macOS →
  VNC, Linux → SSH, OUs as folders). Each AD account (bind, domain
  controllers, other computers) can be an existing credential or typed
  into the provider and kept in the vault. Providers refresh at launch,
  on a timer, and on demand (Ctrl+Shift+R). A provider is a folder named
  after it: rename the provider and the folder is renamed with everything
  inside; a folder holds one provider.
- Updates: Help ▸ Check for Updates…, and once a day by itself unless
  Help ▸ Check for Updates Automatically is switched off. A new version is
  shown with its notes and installed when you agree; installing restarts
  the app, so it asks first when sessions are open. See "Updates" below.
- The vault key is kept in `vault.key`, protected by Windows for your
  account (DPAPI). Before the vault unlocks, Windows confirms it is you:
  Windows Hello, or your account password where Hello is not set up.
  Vault ▸ Confirm It's You Before Unlocking turns that off (after one
  last confirmation); with it off, showing a stored password asks nothing
  either.

### Keyboard

App shortcuts use Ctrl+Shift, Ctrl+Alt and Alt+Shift so that plain
Ctrl+letter keys keep going to the terminal. The ones for tabs are about
the pane that has the focus. (Ctrl+Shift+T, which opened a workspace tab
up to 0.5.0, is gone: a tab is always a session now.)

| | |
|---|---|
| New connection / new local terminal | Ctrl+Shift+N / Ctrl+Alt+T |
| New workspace (another window) | Alt+Shift+N |
| Search connections | Alt+Shift+F |
| Next / previous tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Close tab / pane / workspace | Ctrl+Shift+W / Alt+Shift+W / Ctrl+Alt+W |
| Rename tab | Ctrl+Alt+R |
| Move tab to a new pane on the right | Ctrl+Shift+M |
| Split right / down (an empty pane) | Alt+Shift+= / Alt+Shift+- |
| Next / previous pane | Ctrl+Shift+] / Ctrl+Shift+[ |
| Reconnect the session showing in the pane in use | Alt+Shift+R |
| Find in the terminal / next / previous | Ctrl+Shift+F / Ctrl+Shift+G / Ctrl+Alt+G |
| Browse files of the focused session | Ctrl+Alt+F (was Ctrl+Shift+F up to 0.2.1) |
| Sync providers | Ctrl+Shift+R |
| Toggle sidebar | Ctrl+Shift+B |
| Terminal text size | Ctrl+= / Ctrl+- / Ctrl+0 |
| Terminal copy / paste | Ctrl+Shift+C / Ctrl+Shift+V (or right-click) |

## Updates

Once a day, and when asked, Toolbox reads a small file attached to the
newest release on GitHub (`update.json`). An update is installed only if
that file carries a signature made with Toolbox's update key and the
downloaded package is exactly the file it describes (length and SHA-256):
whoever controls the place the files are served from can withhold an
update but not supply one. A check sends a request for that file with the
app's version, build number and processor type, and nothing about your
connections or credentials.

Installing replaces the files in the folder Toolbox runs from, so that
folder has to be one you may write to (not Program Files); otherwise the
app says so and you replace the folder by hand. Your connections, vault
and settings are elsewhere and are not touched. Once the files are in
place the app tells Windows to draw its icons afresh (the icons on the
desktop blink once): Windows otherwise goes on showing a shortcut with
the icon the program had before. A copy you built yourself
(`tools\build.ps1 app`) does not look for updates.

## Not there yet

Compared with the Mac app: **VNC** (a VNC connection says so instead of
opening), code signing (the installer and the app are unsigned), and
selecting several sidebar items at once. Local terminals are Windows
Terminal's windows where the Mac runs a shell in its own
terminal: the app's themes, text size and find bar do not reach them, and
its shortcuts do not work while one has the keyboard. From the Mac's
0.3.0, one switch is missing: View ▸ Remote Desktop ▸ Retina Resolution,
which asks for a desktop with a quarter of the pixels and magnifies it.
Microsoft's control cannot magnify a picture dependably (its zoom leaves
graphics-pipeline output unscaled and takes the app down when it is set
at the wrong moment), so Windows always asks for the pane's full pixel
size. From its 0.6.0, the switch for ⌘C, ⌘X, ⌘V, ⌘A and ⌘Z has no
counterpart, because nothing here needs turning into a Control shortcut:
the keys are Control shortcuts already. From its 0.6.1: a remote desktop
that is over shows its reason on black, where the Mac keeps the last
picture of the desktop, darkened, under the words (nothing can be drawn
over the control's window here). Since the bar above a session went
(0.6.3, there as here), the title a remote shell gives itself is shown
nowhere for SSH. `CLAUDE.md` has the details and the order.

## Trying it without real hosts

`tools\e2e` packages a throwaway setup; nothing in it touches your real
data. `capture.ps1` and `ui.ps1` only ever see a copy started from this
repository's `build` folder: a Toolbox you are running for real beside it
is not photographed, read or typed into.

```powershell
tools\e2e\make-fixture.ps1                           # keys, known_hosts, fake op with a few dozen logins, store -> build\e2e
tools\e2e\make-rdp-server.ps1                        # once: builds the RDP test server (fetched from the Mac repository, a few minutes)
tools\e2e\servers.ps1 start                          # SSH+SFTP :2222, FTP :2121, FTPS :2122, RDP :3390 and :3391 (demo / secret)
tools\e2e\launch.ps1 --connect echo --files ftp-local   # relaunch against the fixture, owner check off
tools\e2e\capture.ps1                                # screenshot every window of the test copy into build\e2e\shots
tools\e2e\ui.ps1 tree                                # drive the app: tree, invoke, click, drag, keys, text, cursor (which pointer Windows shows over something)
tools\e2e\update-rehearsal.ps1                       # a whole self-update from a test feed, and the tampering it must refuse
tools\e2e\servers.ps1 stop
```

The test servers are also available on their own:

```powershell
cd core
cargo run --example echo_server --features test-support -- --key <openssh-private-key>   # SSH + SFTP on 127.0.0.1:2222
cargo run --example ftp_server --features test-support -- --port 2121 [--tls]            # FTP or FTPS
```

The RDP test server on 3390 draws plain bitmaps and honours resize
requests; the one on 3391 offers the graphics pipeline. Both ask for
whatever the app announces on its clipboard and log its size, never its
contents, and name every key they see. Their certificates are
self-signed, so the certificate warning comes first.
`tools\e2e\servers.ps1 start -RdpArgs '--pointers'` gives the one on 3390
a pointer that changes as a desktop's does (two arrows on the left, the
arrow in the middle, none on the right) and has it ask for nothing from
the clipboard; `tools\e2e\ui.ps1 cursor -Id RdpPane -X 10` then says
which cursor Windows shows a tenth of the way across the pane.
`-RdpArgs '--end-after 10'` has it end every session ten seconds after it
started, the way a host does over its idle time limit (the tab stays, to
be reconnected), and `-RdpArgs '--sign-out-after 10'` does it as a
sign-out (the tab closes). `tools\e2e\servers.ps1 stop -Only ssh` ends
the SSH server alone, which is a lost connection to every session on it;
`start -Only ssh` brings it back for a reconnect.

Launch arguments: `--connect <id>`, `--files <id>` and `--local-terminal`
(all may repeat; each is a tab of the first window's pane),
`--local-terminal-profile <name>`, `--expand-all`, and the testing aids.
Those that name a tab count the tabs of the first window from 1, pane
after pane in the order of the layout, as they are at that moment; panes
are counted the same way, and windows in the order they were opened.
`--demo-drop <tab number or connection id> <pane> <left|right|top|bottom|center|strip>`
lets a tab or a sidebar connection go on that part of a pane as a drag
does (may repeat; the first after 3 s, each further one 1.5 s later),
`--demo-drag-out <n>` lets a tab go outside every window,
`--demo-split` does Split Right two seconds after launch,
`--demo-select-tab <n>` shows that tab for three seconds and then the
last one again (`--demo-select-tab-stay` leaves it showing),
`--demo-next-tab` does Show Next Tab, `--demo-close-tab <n>` closes that
tab, `--demo-close` closes the pane in focus with all its tabs,
`--demo-new-workspace` opens a second workspace and `--demo-move-tab <n>`
moves that tab into it, `--demo-search <text>` types into the toolbar's
search field and presses Return there (`--demo-search-open` goes on and
opens what was found), `--demo-detach-tab <n>` makes that tab a window of
its own as Move Tab to New Window does, `--demo-terminal-from <n>` opens
a local terminal from that window, `--demo-toggle-sidebar <n>` asks for
its sidebar, `--demo-rejoin-tabs <n>` sends it back to the tabs,
`--demo-window-size <width> <height>` resizes the window seven seconds
after launch, `--demo-find <text>` (searches the terminal showing in the
focused pane and logs what was found), `--demo-reconnect <secs>` (after
that long, logs for every tab whether its session is running or over,
what a right-click in it comes to and what the tab's menu holds, then
reconnects every session that can be), `--demo-files-open <name>` (opens
that folder in the first file browser), `--edit-connection <id|new>`,
`--edit-credential <id|new>`, `--edit-provider <id|new>`,
`--set-folder-credential <path>`, `--demo-credential-search <text>`
(credential pickers open with that search typed),
`--demo-provider-account <provider-id>`,
`--demo-secrets <connection|credential|provider>` (stores a password of
each kind and opens that editor on it, to try the eye; only in a run
against a store named in the environment),
`--demo-provider-rename <provider-id> <name>`,
`--demo-folder-rename <path> <new path>`, `--unlock-vault`,
`--assume-keyboard` (treats remote desktop panes as the one in use when
the app cannot be in front; for clipboard checks, never for normal use)
and `--rdp-expose-control` (puts the Remote Desktop control's windows
back into the accessibility tree, which brings back the lost keystrokes
0.3.0 fixed; for seeing the difference). The update rehearsal's aids
(`--updater-feed`, `--updater-key`, `--updater-pretend-build`,
`--demo-update`, `--demo-update-install`) are honoured only in a run
against a store named in the environment. Environment overrides:
`TOOLBOX_STORE_PATH`, `TOOLBOX_VAULT_PATH`, `TOOLBOX_VAULT_KEY_PATH`,
`TOOLBOX_SETTINGS_PATH`, `TOOLBOX_KNOWN_HOSTS`, `TOOLBOX_LOG_PATH`,
`TOOLBOX_WEBVIEW_DATA`, `TOOLBOX_UPDATES_DIR`.

## Security

`docs/SECURITY-REVIEW.md` records the review findings and residual risks,
with an addendum per security-relevant change (most recently for 0.4.0,
stored passwords that can be shown and the clipboard's log, for 0.4.1,
what the test tools may touch when a copy is in real use, and for 0.6.3,
sessions that share a pane and several windows).

## License

Toolbox is proprietary software, not open source. Copyright (c) 2026
tacticalbadger. All rights reserved.

The source is public so that it can be read. You may download and run the
released app. Copying, changing or redistributing the code or the app needs
written permission. The terms are in [`LICENSE`](LICENSE).
