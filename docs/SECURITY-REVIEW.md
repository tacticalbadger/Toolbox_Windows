# Security and bug review — 2026-11-13

Scope: the whole repository as of the phase 4 build (SSH, SFTP, RDP, VNC,
vault, credentials, 1Password and Active Directory providers). Method: a
read-through of every Rust and Swift source file, `cargo clippy` on all
targets, `cargo audit` on the dependency tree, and the end-to-end runs
against the in-process SSH and RDP servers.

## Fixed in this pass

| Area | Finding | Fix |
|---|---|---|
| Core | A panic while holding a mutex would poison it and turn every later lock into a crash | `lock_or_recover` recovers the guard everywhere the core locks |
| Core | Records holding passwords derived `Debug`, so a stray log line could print them | Redacting `Debug` impls for `SshAuth`, `RdpConfig`, `BindCredentials`, `Secret`, `ResolvedCredential` |
| Core | `connections.json` and `vault.json` were written with default permissions | Written as mode 0600 |
| SFTP | A hostile server could answer a listing with names like `../x` and steer a download outside the chosen folder | Core drops names containing `/`, NUL, `.` or `..`; the app only ever writes the last path component |
| SSH | No timeout on the authentication exchange, so a server that accepts TCP but never answers would hang the pane | 60 s auth timeout |
| Vault | If the owner check (Touch ID or password) was unavailable the vault unlocked anyway | Unlock now refuses with a reason |
| App | Closing a pane while its credentials were still being resolved left a connected "zombie" session with no UI | Terminal, RDP, VNC and SFTP panes ignore a late start after close |
| App | An unreadable store could crash the app at launch | Falls back to a temporary store with an alert |
| App | Passwords lingered in closed RDP/VNC views | Cleared on terminate |

## Reviewed and acceptable

- **Host keys.** Unknown keys prompt with the SHA-256 fingerprint and are
  recorded in `~/.ssh/known_hosts`; a changed key refuses to connect.
- **Secrets at rest.** Vault entries use XChaCha20-Poly1305 with a random
  nonce and the entry id as associated data; the key is random, lives in the
  login Keychain as this-device-only, and is held in memory behind
  `Zeroizing`. 1Password items are fetched at use time and never written.
- **Subprocess use.** The `op` CLI is run with an argument vector, never a
  shell, with user-configured vault and account names as separate arguments.
- **LDAP.** LDAPS first; the plain-LDAP fallback is a per-provider setting
  that defaults on to match the previous Royal TS script, and a sync that
  used it reports a warning. Certificate validation defaults on.
- **Remote content.** Terminal OSC 52 clipboard reads are denied; link
  opening is limited to http, https and mailto.
- **Logging.** No code path logs credentials; error messages carry host and
  user names only.

## Residual risks and known gaps

- **RDP server certificates are accepted without validation.** This matches
  the default of most RDP clients for self-signed hosts, and NLA (CredSSP)
  still binds the server's TLS key into the credential exchange, but a
  per-connection "verify certificate" setting is the right next step.
- **`rsa` crate advisory RUSTSEC-2023-0071 (medium).** Timing side channel in
  RSA private-key operations. It is reached only when authenticating with an
  RSA SSH key, the version is pinned by russh, and the fix ships with the
  crate's final release. Ed25519 keys are unaffected.
- **Unmaintained transitive crates** flagged by `cargo audit`:
  `atomic-polyfill`, `basic-toml`, `pin-utils`, `rustls-pemfile`. No known
  vulnerabilities; worth re-checking when upstreams move.
- **Secrets in Swift strings** (prompts, resolved passwords) cannot be
  zeroized; they are released as soon as the session starts.
- **VNC clipboard redirection is on by default**, as in Royal TS. Turn it off
  in `VncSessionView` if sharing the clipboard with a remote is unwanted.
- **No hardened runtime or sandbox yet.** The SwiftPM bundle is ad-hoc
  signed; enable the hardened runtime and a signing identity in the Xcode
  build before distributing.
- **Launch overrides** (`TOOLBOX_STORE_PATH`, `TOOLBOX_VAULT_PATH`,
  `TOOLBOX_KNOWN_HOSTS`, `--connect`, `--files`) exist for testing. They only
  affect the user's own process.

## Not covered

Live testing against a Windows RDP host, a real VNC server, an Active
Directory domain controller, and the Keychain/Touch ID unlock, none of which
are reachable from the development machine.

## Addendum — 2026-11-13, later the same day

Reviewed with the sidebar tree, pane arranging, workspace moves and
automatic pane close added.

- **Drag and drop** uses app-private pasteboard types carrying only node or
  pane ids; drops from other applications are ignored. Folder moves refuse a
  folder dropped into itself, and provider-generated items cannot be moved.
- **Folder paths** are normalized in the core (empty and whitespace-only
  components dropped), so the slash-separated paths in the store cannot
  contain empty segments; deleting a folder requires it to be empty.
- **Moving a pane between workspaces** re-parents the live view; the
  session's credentials are not touched or re-resolved, and the source pane
  is closed without terminating the session.
- **Automatic close** fires only on an end the core marks clean (remote
  logout or sign-out, or a close started here). Failures keep the pane with
  the error text, so a dropped connection cannot silently vanish.
- A crash was fixed where a split view acting as its own delegate recursed
  in AppKit; the delegate is now a separate object.

Verification: 33 core tests, clippy clean, `cargo audit` unchanged from the
morning (one advisory on the pinned `rsa` release candidate, four
unmaintained transitive crates), end-to-end runs for the three-pane layout,
the workspace move and the automatic close.

## Addendum — 2026-11-13, evening: Keychain prompts and code signing

The owner reported a second password dialog ("Toolbox wants to use your
confidential information stored in 'Toolbox vault key'") that came back even
after Always Allow. Cause: the SwiftPM bundle was signed ad hoc, so its
designated requirement was `cdhash H"…"`, which changes with every build, and
the Keychain stores Always Allow against exactly that requirement.

- **Stable signature.** `make app` now signs with a certificate when one
  exists (`TOOLBOX_SIGN_IDENTITY`, Developer ID Application, Apple
  Development, or the "Toolbox Local Signing" identity that `make signing`
  creates) and warns when it falls back to ad hoc. A certificate-based
  requirement (`identifier "com.dobbs.Toolbox" and certificate leaf = H"…"`)
  does not change between builds.
- **The local identity** is a self-signed certificate in the login keychain,
  trusted for code signing by the user in the one-time `make signing` step
  (macOS asks for the login password). It proves nothing to other Macs;
  Gatekeeper still treats the app as unidentified. It only gives the Keychain
  a stable name for the app. Distribution should use Developer ID plus
  notarization, which the script path already supports (hardened runtime
  and timestamp are added for Developer ID identities).
- **Re-owning the key.** When the signing certificate changes, VaultManager
  rewrites the vault-key item so the running build is its creator (staged
  copy, delete old, rename), so a single "Allow" is enough and the key is
  present in at least one item at every step. Ad-hoc builds skip this; they
  have nothing stable to bind to.
- **Rejected alternative.** An identifier-only designated requirement would
  have kept the prompt away for ad-hoc builds too, but any app claiming the
  bundle id could then read the key once the user had allowed it once.
- **Testing aids** added: `TOOLBOX_KEYCHAIN_SERVICE` (separate Keychain
  item, labelled with the service name), `--unlock-vault` (unlock at launch
  and log the outcome) and the standard `-vaultRequiresAuth NO` defaults
  override. They only affect the user's own process; the Touch ID gate is a
  user preference (menu toggle, UserDefaults) the user can change anyway.
- **Denied access** now reads "Access to the vault key in the Keychain was
  denied" instead of a raw status.

Verification: the ad-hoc build creates its own test item
(`TOOLBOX_KEYCHAIN_SERVICE`) and re-reads it on two further launches of the
same build without any SecurityAgent dialog ("vault unlocked" logged each
time). The certificate-signed path could not be exercised in this session
because `make signing` needs the user's login password for the trust step;
the first signed build will ask once for the existing item and must stay
quiet across rebuilds after that.

## Addendum — 2026-11-13, night: connection credentials and folder inheritance

- **Stored passwords.** A connection set to "Username and password" keeps the
  password in the vault under the connection's own id (same XChaCha20-Poly1305
  vault, same Touch ID gate); the store document still never holds a secret.
  Deleting the connection, or switching it to another method, removes the
  secret when the vault is unlocked; a locked vault leaves an orphaned entry
  that nothing references, as with deleted vault credentials.
- **Folder credentials** are a path → credential-id map in the store. The
  core validates the credential exists when assigning, drops assignments when
  the credential or folder is deleted, and carries them through renames.
  Resolution walks up from the connection's folder and ignores assignments
  whose credential no longer exists, so a stale mapping cannot resolve to
  the wrong account. Generated (AD) connections keep their explicit
  credentials; inheritance only applies to connections that opt in.
- **Testing aids** `--edit-connection` and `--set-folder-credential` open
  sheets in the user's own process and touch nothing else.
- Core tests: 35 pass (two new: folder inheritance across renames, deletes
  and reopen; auth-kind JSON round trip). End-to-end: a connection in a
  folder with a prompt-type credential asked for that credential's username;
  a stored-password connection with nothing in the vault reported it instead
  of connecting.

## Addendum — 2026-11-16: File Transfer connections and provider accounts

- **FTP** sends the password and file contents unencrypted. The editor
  labels it "FTP (not encrypted)" with a warning, and the browser's status
  line says so while connecting. SFTP and FTPS are offered first.
- **FTPS** verifies the server certificate with the system trust store.
  When verification fails the user sees the reason and decides; "Connect
  Anyway" keeps encryption but not server authentication, for that one
  connection only (nothing is remembered). Tests cover refuse, accept and
  pre-approved paths.
- **Listing names** from FTP servers get the same guard as SFTP: names
  containing `/`, NUL, `.` or `..` are dropped, so a hostile server cannot
  steer a download outside the chosen folder.
- **Provider-owned accounts** for AD are ordinary vault credentials (same
  encryption and Touch ID gate), removed with their secret when the
  provider stops using them or is deleted.
- **Active Directory finding**: every domain controller behind
  the AD domain used for testing presents a 1024-bit RSA certificate, which macOS
  refuses. Verified LDAPS is impossible until those are reissued; the
  "Accept untrusted certificates" option keeps the bind encrypted but
  unauthenticated, which is still far better than the plain-LDAP fallback
  (that sends the bind password in clear and defaults to on — flagged to
  the owner, not changed).
- `cargo audit` unchanged by the new crates (suppaftp, async-native-tls;
  libunftp only under `test-support`).


## Addendum — 2026-11-18: Windows port, core changes

The core now builds and its 37 tests pass on Windows (ARM64). What changed
that touches security:

- **File permissions.** `restrict_permissions` set mode 0600 on
  `connections.json` and `vault.json`. On Windows it is a no-op: the files
  live under `%APPDATA%\Toolbox`, whose inherited ACL already grants
  access to the owning user, SYSTEM and Administrators only. Nothing is
  made more open than before; the function keeps its Unix behaviour
  behind `cfg(unix)`. If the store path is ever pointed outside the
  profile (the `TOOLBOX_STORE_PATH` override), the caller owns the ACL.
- **SSH agent.** On Windows the agent is reached through the named pipe
  `\.\pipe\openssh-ssh-agent` (Windows OpenSSH; 1Password's SSH agent
  serves the same name). An explicit `socket_path` on the connection or an
  `SSH_AUTH_SOCK` that names a `\.\pipe\` path overrides it. Named pipes
  are local-only and the OpenSSH agent checks the connecting user; same
  trust model as the Unix socket. Not yet exercised: the agent service is
  disabled on the dev machine.
- **1Password CLI lookup** now searches `PATH` before the known install
  folders (winget links, `C:\Program Files\1Password CLI`), on all
  platforms. A hostile `op.exe` earlier on `PATH` could impersonate the
  CLI, the same exposure as any tool launched by name; an explicit path in
  the provider settings still wins and is the recommendation for shared
  machines.
- **Home directory** for `~/` expansion comes from `std::env::home_dir`
  (`USERPROFILE` on Windows) instead of `HOME`.
- **IronRDP removed** with `rdp.rs` and its test server; the Windows app
  will use Microsoft's RDP client control, which brings its own
  certificate and CredSSP handling. The review items about RDP
  certificate verification no longer apply to the core.
- The vault key is no longer in a Keychain. Its Windows storage (DPAPI
  blob, Windows Hello gate) is app-side work still to come and gets its
  own addendum.

## Addendum — 2026-11-19: the Windows app (vault key, owner check, terminal, RDP)

The WPF shell now exists. What it adds or changes that touches security:

- **Vault key storage.** The 32-byte key is generated by the core on first
  use and kept in `vault.key` next to the vault (`%APPDATA%\Toolbox`),
  encrypted with DPAPI for the signed-in Windows account
  (`ProtectedData`, CurrentUser scope, a fixed purpose string as optional
  entropy). The file is JSON (`version`, `protection`, base64 blob) so a
  stronger scheme can replace it later. The key is handed to the core for
  the unlock call and the managed copy is zeroed afterwards.
  *What DPAPI does and does not give:* the blob is useless to other
  accounts and other machines, but any process running as the same user
  can ask DPAPI to decrypt it. That is the same position as the Mac
  build, where the app reads its Keychain item silently.
- **Key and vault must match.** A new key is only generated when no key
  file exists. If the vault already holds entries under a key that is
  gone, the freshly written key file is removed again and the user is
  told to restore `vault.key` or start a new vault, instead of leaving a
  key on disk that opens nothing. A key file that DPAPI cannot decrypt
  (other account, other PC) or that does not open the vault is reported
  as such; nothing is deleted.
- **Owner check.** Before the vault unlocks (once per launch), Windows is
  asked to confirm the person at the keyboard: Windows Hello through
  `UserConsentVerifier` when it is set up, otherwise the standard Windows
  Security dialog asking for the account's password
  (`CredUIPromptForWindowsCredentials`, current user pre-filled), which
  Windows then checks with `LogonUser`. **The password fallback goes
  beyond the recorded decision ("owner check: Windows Hello") and is
  flagged to the owner**: the dev machine is domain-joined with no Hello
  enrolled, where Hello alone would make the vault unusable, and the Mac
  build's check also falls back to the login password. Details:
  - Only the password is taken from the dialog. It is checked against
    the account Toolbox runs as, whatever name the dialog showed, so
    another account's password does not pass.
  - The password stays in unmanaged memory and is wiped before the
    buffers are freed; it is never stored, logged or turned into a
    managed string.
  - A wrong password counts towards the account's lockout policy like
    any other failed logon. Three attempts, then the unlock fails.
  - An interactive logon type is tried first (it also works from cached
    credentials with no domain controller in reach), then the network
    type where policy refuses the first.
  - Not exercised with a real password or with Windows Hello: the dialog
    appearing, its text, and cancelling were checked; the owner needs to
    complete one unlock each way.
- **The check is a gate, not encryption.** As on the Mac, it stops
  someone at an unlocked desk, not code already running as the user
  (which could call DPAPI itself). Turning the check off (Vault ▸ Confirm
  It's You Before Unlocking) now itself requires passing the check, which
  the Mac build does not do. The switch lives in `settings.json`, which
  the user's own processes can edit; there is deliberately no
  command-line flag that skips the check (the end-to-end fixture uses its
  own settings file instead). A stronger design would bind the key to a
  Windows Hello credential (`KeyCredentialManager`); not done.
- **Terminal.** The terminal is xterm.js inside WebView2. It only ever
  loads the page shipped next to the executable, served under a virtual
  host name in the reserved `.example` domain; any other navigation, new
  window or permission request is refused, dev tools, context menus,
  autofill, password saving and browser shortcuts are off, and the page's
  Content-Security-Policy allows no network and no inline script. Remote
  output is untrusted input to xterm.js's parser, as it was to SwiftTerm.
  OSC 52 clipboard access is not wired at all (the Mac build let remote
  programs write the clipboard); copy and paste are done by the app on
  explicit keys. Links open only with Ctrl+click and only `http`,
  `https` and `mailto`. The WebView2 profile lives in
  `%LOCALAPPDATA%\Toolbox\WebView2`.
- **xterm.js supply chain.** xterm.js and three addons are fetched from
  the npm registry by `tools\build.ps1 assets`, pinned by version and
  SHA-512; a tarball that does not match is refused. They are not in git.
  NuGet restores come from nuget.org only (`app\nuget.config`).
- **RDP.** Sessions run in Microsoft's client control (mstscax), with
  CredSSP on and authentication level 2: when the server's certificate
  cannot be verified the standard Windows warning is shown and the user
  decides, per connection. This closes the Mac build's "accept any RDP
  certificate" finding. The password is handed to the control for the
  connection and not kept by the pane. Clipboard redirection is on;
  drives and printers are not redirected.
- **Prompts.** Trusting an unknown SSH host key and accepting an
  untrusted FTPS certificate both default to Cancel; the fingerprint text
  can be selected and copied for comparison.
- **Log file.** `%LOCALAPPDATA%\Toolbox\logs\toolbox.log` records what
  happened (connections by name and host, prompts by title, provider
  sync counts, errors). No passwords, keys or key material are written;
  prompt titles can contain a username and host.
- **Launch arguments.** `--connect` and `--files` open connections;
  the remaining ones (`--edit-…`, `--demo-…`, `--unlock-vault`,
  `--expand-all`) are testing aids that only drive paths a person can
  reach with the mouse. None bypasses the owner check.
- **End-to-end harness.** `tools\e2e\ui.ps1` drives the app through UI
  Automation and synthetic input; it types only when Toolbox is in the
  foreground. The fixture's keys, vault and vault key live under
  `build\e2e` (gitignored) and are throwaway.
- `cargo audit` has not been run on this machine (not installed).

## Addendum — 2026-11-19: packaged builds and the Releases page

- **Not code-signed.** `tools\build.ps1 package` produces a zip per
  architecture (ARM64, x64) with no signature. Windows marks the download
  and SmartScreen warns before the first run; the release notes tell
  people to unblock the zip and choose "Run anyway". That trains exactly
  the habit a signature exists to prevent, and nothing lets a recipient
  tell a genuine build from a modified one except the `SHA256SUMS` file
  published next to it (which only helps if they check it, and only as
  far as they trust the Releases page). A code-signing certificate is the
  fix and is not in place.
- **The .NET runtime is inside the package** (self-contained), so nothing
  has to be installed, and so Windows Update does not service it:
  security fixes to .NET reach users only through a new Toolbox release.
  The WebView2 runtime is the system's and keeps updating itself.
- **Publishing.** `tools\publish.ps1` refuses packages whose checksums or
  build number do not match the current commit and requires that commit
  to be on `origin/main`, so a release always corresponds to code that is
  in the repository. It creates the release through the GitHub API with
  the token Git Credential Manager already holds for the repository,
  obtained with `git credential fill`; the token is used for those calls
  only and is not printed, logged or written to disk.
- **What is in the package.** The app, the core DLL, the .NET runtime,
  the WebView2 loader and the terminal page with xterm.js. No
  connections, credentials, keys or settings: each person's data is
  created on their own PC. The end-to-end fixture and its throwaway keys
  live under `build\e2e` and are not packaged.

## Addendum — 2026-11-19, later: identifiers in history and in released binaries

Scope: what the two repositories and the published packages reveal about
the environment they come from. No code path of the app changed.

- **A real internal hostname was public.** The test data of the
  1Password parser in the Mac repository named an internal system by its
  full DNS name, in every commit but the first and under the `v0.2.0`
  tag. It is not a credential, but it tells an outsider one host name and
  the internal DNS suffix. Both were replaced with `corp.example` names
  by rewriting the history, and `main` and the tag were force-pushed; a
  fresh clone was searched commit by commit afterwards and has no
  occurrence left. Residual: the name was public for some hours and must
  be treated as known; GitHub keeps commits that nothing points at for
  some time, reachable by their old ids, until its own cleanup or a
  request to GitHub Support; and a clone made earlier still holds the old
  history and would publish it again if it were force-pushed.
- **The same and more in this repository's oldest commits.** The
  imported Mac tree and the notes of that time carried that hostname, the
  names of the Active Directory domains used for testing, a domain
  account name, a private address, the profile folder of the build
  account and the owner's first name; the first three commits carried a
  personal email address in their metadata. This repository is private,
  so the audience was the people given access. The history was rewritten
  with the usual placeholders and the no-reply address and force-pushed
  with the `v0.1.0` tag; the release kept its files. The same residual
  applies, limited to those people.
- **Build paths in the released DLL.** `toolbox_core.dll` in the 0.1.0
  packages names the build account's profile folder (account name plus
  the domain's short name) a few hundred times: Rust stores source paths
  for panic messages, and the crypto library's C code stores `__FILE__`
  for its error queue. No hostname, key or other secret is among them
  (the machine name was searched for and is absent), and `Toolbox.exe`
  and `Toolbox.dll` are free of them. It hands every recipient a valid
  account name, which is of some use for phishing or password guessing
  and of none to coworkers who know it already. From now on
  `tools\build.ps1 core` rewrites those prefixes (`--remap-path-prefix`
  for Rust; compiler flags scoped to the crypto crate for C), and
  `package` refuses to produce a zip while `Toolbox.exe`, `Toolbox.dll`
  or `toolbox_core.dll` still contains the profile folder in either of
  its spellings, as text or UTF-16. Residual: the 0.1.0 downloads stay as
  they are until the next release replaces them (owner's decision); the
  check covers the three files built here, not the .NET runtime or the
  WebView2 loader, which are built elsewhere; and it looks for the
  profile folder only, so a new kind of embedded detail would need a new
  check.

## Addendum — 2026-11-20: Toolbox 0.2.1 (clipboard with remote desktops; a second read of the Windows app)

Reviewed: everything that changed since 0.1.0, and the whole Windows app and
the Windows-only parts of the core read again. The adversary in mind is a
hostile or compromised host at the other end of a session. Method: a
read-through, experiments against Microsoft's RDP control with a local
test server, 38 Rust tests and 44 app tests, `cargo clippy`, `cargo audit`
(its first run on this machine) and `dotnet list package --vulnerable`.

Result: nothing was found that lets a host reach beyond what a feature
hands it. One existing behaviour turned out wider than the earlier
addendum said (the clipboard, below) and was narrowed; five smaller
things were changed because of the review (marked "review").

**The clipboard, as it was.** 0.1.0 switched clipboard redirection on and
left the rest to the control, as mstsc does. Measured against the test
server: in that mode the control tells a connected session what the
clipboard holds at connect and again at every change, whichever window
has the keyboard, and hands the content over as soon as the host asks.
Every remote desktop open in Toolbox could therefore read everything
copied anywhere on the PC for as long as it stayed connected. The earlier
addendum's "Clipboard redirection is on" did not say so.

**The clipboard, now.** Sessions connect with the control's manual
clipboard mode (`ManualClipboardSyncEnabled`, then `IMsRdpClipboard`).
The control then tells the host nothing until the pane says so:

- A session is told what this PC's clipboard holds only while its pane
  has the keyboard: Toolbox's window is the active one and the keyboard
  focus is inside that session's control. Sessions in other panes, other
  workspaces or behind another program are told nothing. Checked in the
  app with two sessions open at once: the one in use was told and read
  the text, the other received only the empty list sent at connect.
- When the clipboard changes after an offer, the control itself takes
  the offer back (measured: it sends an empty list), so what was copied
  later in another program was never offered and cannot be asked for.
- What was copied on the remote side reaches this PC's clipboard only
  while the pane has the keyboard, or in the moment it gives it up.
- **What remains readable:** anything on the clipboard when you click
  into a remote desktop, and anything you copy while working in one,
  passwords copied from a password manager included. The host does not
  have to wait for a paste; it can ask the moment it is told. That is
  how every RDP client's clipboard works; Toolbox narrows it to the
  session in front.
- **What a host can do to this PC:** put text or files on the clipboard
  while its pane is in use. The risk is paste-jacking: a compromised
  host swaps the clipboard just before you paste somewhere else. Unlike
  the Mac build, files offered by a host are accepted; they are written
  by Microsoft's control, and only when you paste them.
- Toolbox itself never sees clipboard contents, only whether either side
  has something new. The log records that an offer or a fetch happened
  and for which connection.
- The control's clipboard object is called through its function table
  (it answers no interface query for itself). The positions are those of
  the type library in `mstscax.dll`, and the object is only fetched after
  the control has answered for the interface that defines them.
- **Fail-open, on purpose:** where the control has no manual mode (an
  older Windows), the session falls back to the automatic mode described
  above rather than losing the clipboard, and the log says so. On
  Windows 11 the manual mode is there.
- View ▸ Remote Desktop ▸ Share Clipboard off: new sessions get no
  clipboard channel at all (checked: the test server sees none). For a
  session that is already open, nothing new is offered or fetched, but
  what it was last told stays readable until the clipboard changes.
- `--assume-keyboard` drops the "has the keyboard" condition. It exists
  as a launch argument only, for checks that cannot bring the app to the
  front.

**Fast Graphics.** Off sets the control's `EnableHardwareMode` to false:
no Direct3D device, decoding and drawing in software. Either way the
host's graphics data is parsed by Microsoft's control; nothing of
Toolbox's own decodes it.

**Changed because of the review.**

- *Review:* `cargo audit` reported RUSTSEC-2023-0071 (the "Marvin"
  timing side channel in the `rsa` crate, reached through the SSH
  library when an RSA key signs). The dependencies were updated
  (`russh` 0.65.2, `rsa` 0.10.0, patch releases elsewhere); the audit
  now reports no vulnerability. It still lists two unmaintained crates:
  `basic-toml` (build tooling of the bindings) and `chrono` (dates in
  the SFTP and FTP libraries).
- *Review:* a file's name comes from the server. The download code
  already kept to a plain name inside the chosen folder, but it changed
  a name with separators into its last part without saying so, and it
  let through the names Windows reserves for devices: a download called
  `COM1` would have been written to the serial port, `NUL` thrown away.
  Such names, names with a colon, and names ending in a dot or a space
  (which Windows trims, so they can land on another file) are now
  refused with a message.
- *Review:* a remote program sets the terminal's title, and the terminal
  accepts titles of megabytes. The pane header showed them as they came,
  which a hostile host could use to stall the window. Titles are now
  kept to one line of at most 200 characters.
- *Review:* log entries could be forged. Error text from a server and
  names from a directory went into the log as they were, so a line break
  in them started what looked like a new entry. Control characters are
  now written in escaped form. The end-to-end checks assert on this log.
- *Review:* the RDP pane now switches off every device redirection by
  name (ports, smart cards, plug-and-play and point-of-service devices,
  besides drives and printers). These were the control's defaults; they
  no longer depend on staying so.

**Noted and not changed.**

- **Network Level Authentication is not enforced.** The control asks
  for it, but a server, or someone in the middle, that offers only TLS
  is accepted, and the password then goes to whoever presented the
  certificate, once the certificate warning has been answered with Yes.
  With NLA the same click reveals nothing to someone who does not know
  the password. The Mac build always requires NLA. No setting of the
  control was found that requires it and could be checked here (direct
  CredSSP without negotiation may be one; it needs a real Windows host
  to try). Until then: a certificate warning for a host that normally
  shows none is a reason to say No. The warning's "Don't ask me again"
  box stores the certificate's hash under
  `HKCU\Software\Microsoft\Terminal Server Client\Servers`.
- The certificate warning belongs to the control and blocks the whole
  window, every session in it included, until it is answered.
- The control's zoom (`ZoomLevel`) is not used: setting it while no
  session is up ends the process with an access violation inside the
  control, which would take every open session with it.
- `op` is started without a console window now. Nothing else about how
  it is found or run changed; the earlier note on `PATH` stands.
- The package still carries its own .NET runtime (10.0.15 in 0.2.1); the
  earlier note on servicing stands.

**Releases.** The check that keeps build paths out of a package stopped
the first package of this version: `Toolbox.dll` named the profile folder of the
build account. `dotnet publish` had reused the assembly the ordinary
build compiled a moment earlier at the same commit, and that one records
the full path of its debug file. Every C# build now maps the checkout's
folder to a neutral name, and the package step compiles afresh. 0.1.0's
`Toolbox.dll` was clean (searched again); its `toolbox_core.dll` is as
the previous addendum says.

The repository's releases are immutable (a GitHub setting): a published
release's files and tag cannot be changed, which is what a recipient
checking a download wants. It also means files must be attached before
publishing. The publish script did it the other way round, so 0.2.0 was
published with notes and no files; it stays that way, pointing at 0.2.1,
which is the same code. The script now attaches the files to a draft and
publishes last. Nothing was exposed by this; the cost was a version
number.

**Not verified.** No real Windows host was available: the clipboard rule
is tested against the IronRDP test server, text only (file copy rests on
the control), and the owner's clipboard was not overwritten for a test,
so "a change while another pane is in use is not offered" is shown with
the control alone and, in the app, with two sessions at once. Windows 10
has not run this build.

## Addendum — 2026-11-25: Toolbox 0.3.0 (updates over the air; local terminals; find in the terminal)

**Updates over the air.** From this version an installed copy replaces
itself with a newer one. That is the most powerful thing the app does:
whoever can make a copy accept an update runs code as its user. So the
question for every part is who can make that happen.

*How it works.* Once a day, and from Help ▸ Check for Updates…, the app
fetches `update.json` and `update.json.sig` from the newest GitHub Release
of this repository. The feed names the version, its build number, the
release notes, and for each architecture the package's file name, length
and SHA-256. The package is downloaded from that version's release,
checked against length and hash, unpacked next to the app's other local
data (`%LOCALAPPDATA%\Toolbox\updates`), and the unpacked copy is started
to put its own files in the place of the old ones once the old app has
closed (`UpdateInstaller`).

*What is trusted.* One key: ECDSA on P-256 with SHA-256. Its public half
is a constant in the app (`Updates.PublicKey`). The feed's bytes have to
carry its signature before a single field is read; the package is covered
by the hash in that signed feed. Nothing else is trusted: not TLS, not
GitHub, not the file's name or where it came from.

- **Someone who controls what is served** (the hosting, the account's
  releases, the network path) can withhold an update: serve an old feed,
  or none. A copy that is cut off this way is not told. They cannot
  supply one: a feed they write has no signature, a package they swap
  does not match the signed hash. Both are refused and logged, and the
  update rehearsal (`tools\e2e\update-rehearsal.ps1`) checks both.
- **An old feed served again** is accepted as genuine, and does nothing:
  an update has to have a higher build number than the running copy, and
  the build number is the commit count, which only goes up. There is no
  way back to an older version through the updater.
- **Someone who has the private key** can make every installed copy
  install anything. The key is in the Windows key store of the account
  releases are made from (Microsoft Software Key Storage Provider, which
  keeps it encrypted for that account), under the name "Toolbox Update
  Key". It is exportable on purpose, so that a copy can be kept in a
  password manager; that means any program running as that account can
  export it too. It is not in the repository, and `tools\update-key.ps1`
  writes it to a file only when asked to (`export`).
- **There is no second way in.** Sparkle, on the Mac, also accepts an
  archive signed with the Developer ID, and reads a badly signed feed
  after 20 days. Here nothing but the key works, in both directions: a
  stolen code-signing certificate (there is none yet) would not help an
  attacker, and a lost key means no installed copy can be updated again;
  everyone downloads the next version by hand.
- **The builds are still not code-signed.** For the first download
  nothing changed: the zip and `SHA256SUMS` come from the same place over
  HTTPS. From then on updates are better protected than that first
  download.

*What the app does with what it fetches.* The feed is limited to 256 KB
and its signature to 1 KB. Parsing is strict (`UpdateFeed.Parse`): a
version is three numbers, a build number is in a plausible range, a
package's file name must be exactly the one name that version and
architecture has (the feed carries no address; the download address is
built from the repository's and the version), a hash is 64 hexadecimal
digits. Release notes are shown as text, with control characters removed,
never interpreted. Redirects are followed, as GitHub needs, but not to
plain HTTP. The download stops when it is longer than the feed said.
Unpacking refuses entries that would land outside the folder, and the
result has to contain the app.

*Installing.* The swap moves the old version's files aside (those its
`files.txt` lists, and those the new version replaces) and copies the new
ones in; a file neither version knows is left alone, and a failure
half-way puts the old files back. The old list is read as data: a line
that is not a plain path below the folder is ignored, so a tampered list
cannot make the update move files elsewhere. `Toolbox.exe --apply-update
<folder> <process id>` is how the unpacked copy is told to do this. Run by
hand it copies the files of the copy that was started into a folder that
already holds a Toolbox, with the caller's own rights; it gives nobody
anything they did not have.

*What a local program can do.* Anything running as the user can already
replace the app's files, since the app lives in a folder the user can
write to (that was true of the zip before, and updating requires it), and
can alter a download between its check and its use. The updater adds no
way to gain rights: nothing runs elevated.

*Where it does not run.* A build made with `tools\build.ps1 app` does not
look for updates; only a packaged one does. A run against a store named
in the environment (a test run) looks nowhere unless the rehearsal's
arguments name a feed, and only such a run accepts a feed, a key or a
pretended build number from the command line: the everyday app takes none
of them.

*What a check tells GitHub.* The request for the two files, with
`Toolbox/<version> (build <n>; win-arm64|win-x64)` as the User-Agent, from
the PC's address, once a day. Nothing about connections, credentials or
the account.

*Not verified.* An update between two published releases (the first real
one will be 0.3.0 to whatever comes next); the x64 package updating on
x64 hardware; a copy in a folder it may not write to (the app says so and
installs nothing: read in the code, not seen); cancelling a download.

**Local terminals.** A local terminal is a window of the user's Windows
Terminal, moved into a pane. The owner chose this over a shell in the
app's own terminal.

- The app starts `wt.exe` with fixed arguments (`-w new --focus`, and
  `new-tab -p <name>` for a named profile), passed as separate arguments,
  never through a shell. It runs no shell itself and passes no command:
  nothing in the store, and no launch argument, can make it run one.
  What a profile runs is what the user set up in Windows Terminal.
- Profile names for the menu are read from Terminal's settings file,
  which the user edits by hand: as data, visible profiles only, and a
  name with control characters or of more than 100 characters is left
  out.
- `wt.exe` is looked for at the alias Windows keeps for the installed app
  (`%LOCALAPPDATA%\Microsoft\WindowsApps`) first, then on `PATH`. Where
  Terminal is not installed, a `wt.exe` planted on `PATH` would be
  started. The same holds for `op`; both are the user's own search path.
- **Which window is taken.** The new window is told apart by being a
  Windows Terminal window that was not there a moment before. A program
  already running as the user could open a window of that class at that
  moment and have it shown in the pane, and what is typed there goes to
  it. Such a program can read the user's keys by simpler means; noted,
  not defended against.
- A window in a pane is a child window of another process: the two
  programs' input is handled together from then on, so if one hangs the
  other can stop taking keys. Closing asks the window to close and waits;
  a window that will not close is handed back to the desktop, never
  destroyed, and a running Toolbox ends no shell.
- **When Toolbox is killed outright** (or crashes) with a terminal in a
  pane, Windows destroys that window with it, and Windows Terminal keeps
  the shell running with no window anybody could reach it through. So
  each run writes down its terminals' shells
  (`%LOCALAPPDATA%\Toolbox\terminals\<process id>.txt`: process id, start
  time and name, of itself and of each shell), and the next start ends
  the shells of runs that are gone, with what they started
  (`TerminalLedger`). This is the one place the app ends processes. A
  process is ended only if its id, start time and name all match what was
  written down, so a reused process id cannot hit a bystander; the file
  is the user's own, and someone who can edit it can already end the
  user's processes. A Terminal window of the user's own in the same
  Terminal process was not part of any test.
- To tell an idle shell from one that runs a program, the app reads the
  system's process list (names and parents). The name appears in the
  "still running" question and nowhere else.
- The window's title is whatever the program in the terminal sets, which
  can be a host reached with `ssh` from it. In the tab, the pane's header
  and the log it is kept to one line of at most 200 characters without
  control characters, like an SSH session's.
- While a local terminal has the keyboard, every key goes to Windows
  Terminal: the app sees none of them, and installs no keyboard hook to
  change that.

**Hosted windows and lost keystrokes.** With a remote desktop on screen,
keys typed elsewhere in the window could be dropped (of "web" typed
quickly into the sidebar's filter, the "w" arrived). They were dropped,
not sent to the remote desktop: the test server's key count did not
move. The cause is in how WPF reports changes to accessibility tools
when another program's window is part of its tree; panes that host such
a window (remote desktops, local terminals) are now one element to those
tools (`NativePanePeer`). Recorded here because input that silently goes
missing matters where passwords are typed.

**The terminal page.** Find uses xterm.js's search addon (0.16.0, fetched
from the npm registry and pinned by SHA-512 like the other three). Its
highlighting needs `allowProposedApi`, which is now on: it lets the page's
own script call interfaces xterm.js still marks as proposed, and gives a
program in the terminal nothing new. The find bar is part of the same
page, under the same content security policy (no network, no inline
script). What is searched for stays in the page; the app is told how many
matches there were, for the log, only by the `--demo-find` testing aid.

**The store.** A folder holds one provider now, on every route, and a
provider the store would refuse is refused before the accounts typed into
it are written to the vault, so a refusal leaves no secret behind. An
older document with two providers in one folder is put right when it is
opened, in memory; nothing is deleted, and the file is only written by
the next change.

**Dependencies.** `cargo audit` reported one advisory published since
0.2.1: RUSTSEC-2026-0592, a stack overflow in the `url` crate's
`Url::origin()` on nested `blob:` addresses. The core reaches that crate
through its LDAP and FTPS libraries. Updated to the fixed version
(2.5.9) in `core/Cargo.lock`; the audit is clean again apart from the two
"unmaintained" notes it had before (`basic-toml`, `chrono`).

**Found and not done.** A package carries xterm.js's license text and no
other third party's (WebView2's loader, the crates the core is built
from). Their licenses ask for the notice to travel with copies; a build
step that collects them is still to do, as on the Mac.

## Addendum — 2026-11-25, later: Toolbox 0.3.1 (an installer and a disc image)

Nothing in the app's handling of secrets, sessions or updates changed.
What is new is how a first copy reaches a PC, and one registry value the
app now writes.

**The installer** (`Toolbox-<version>-win-<arch>-setup.exe`, made with
Inno Setup 7.1.1 from `tools\installer\Toolbox.iss`).

- It installs for the current user only and never asks for elevation
  (`PrivilegesRequired=lowest`): files under `%LOCALAPPDATA%\Programs`,
  one uninstall entry and one shortcut under `HKCU` and the user's Start
  menu. Nothing machine-wide is written, so it adds no service, no
  scheduled task, no file association and nothing that runs at sign-in.
- **It is not code-signed**, like the app. Whoever downloads it has the
  release page's `SHA256SUMS` and nothing stronger to tell a genuine
  installer from another; SmartScreen warns once. The updates that follow
  do not rest on this: they are checked against the update key. A
  certificate is the fix, and is still open.
- The installer's choice of folder is not taken at its word. A folder
  that holds anything and no `Toolbox.exe` is refused, and a `files.txt`
  is only believed (as the list of what to remove) in a folder that holds
  `Toolbox.exe`: the list decides what gets deleted, on a later install
  over the copy and at uninstall, so entries that are not plain names
  below the folder (a drive, a `..`, a leading backslash) are skipped.
  The uninstaller removes what was installed and what the app's own list
  names; files nobody listed stay. It removes
  `%LOCALAPPDATA%\Toolbox\updates` (downloads) and leaves
  `%APPDATA%\Toolbox` (connections, vault, settings) alone.
- A running copy is detected (its program cannot be opened for writing)
  and the installer or uninstaller stops with words, where the default
  would have Windows close the app, sessions and all.
- Setup's internal tables are left uncompressed so that the build can
  look through the finished installer for the build machine's paths, as
  it does for the other binaries; `package` refuses one that has any.
  Inno Setup does not store where the files came from, and the installer
  holds no account name (checked on the first build).

**The disc image** is made by Windows' own disc-writing component
(IMAPI2), read back by mounting it, and compared file by file with what
went in, as in the owner's other Windows app. It holds the installer and
the same folder as the zip; nothing on it runs by itself (Windows has no
AutoRun for mounted images).

**The app and the registry.** At start the app now writes its version
into `DisplayVersion` (and the two numbers beside it) of the uninstall
entry the installer made, so that "Installed apps" follows a copy that
updated itself. It does so only when that entry's `InstallLocation` is
the folder the app runs from; a copy elsewhere, or one that was never
installed, writes nothing. It is the app's first write to the registry,
and it is confined to that one key under `HKCU`.

**The build machine** gained Inno Setup, installed per user from winget
(publisher's installer, hash checked by winget). Its licence allows this
use; its authors ask commercial users to buy a licence, which is the
owner's to decide.

Checked with `tools\e2e\check-installer.ps1` on both packages (x64 under
emulation): the refusal, the install compared with the package, what
Windows was told, a self-update of the installed copy from the signed
feed, the uninstaller refusing while the app runs, and the uninstall
leaving only a file of the user's own.

## Addendum — 2026-12-03: Toolbox 0.4.0 (showing stored passwords; the clipboard's log)

The Mac app's 0.5.1 and 0.6.0, as far as they have anything to build on
Windows. The Mac's own addenda for those versions are in its repository;
what follows is what is true here.

### Showing a stored password

A password the user typed into Toolbox can now be read back in the editor
it was typed into: a vault credential's password and key passphrase, the
password of a connection with its own username and password (any type),
and the password of an account typed into an Active Directory provider. A
stored private key is still never shown, and a credential kept in
1Password has no secret in Toolbox to show.

*Before:* the vault is opened once per launch (Windows Hello or the
account password) and stays open. Someone at an unattended, unlocked PC
with Toolbox running could connect to every host, and could not read a
single password: no path in the app led from the vault to the screen.

*Now there is one, behind its own question.* `VaultManager.SecretToShowAsync`
is the only way a stored secret reaches a field. It runs the owner check
(`OwnerCheck.VerifyAsync`, the same check as for the vault) every time it
is called, also while the vault is open. When the vault is still locked,
opening it is that question, and it is not asked twice. Windows' dialog
names what is about to be shown. Cancelling leaves the field as it was.

- Until the question is answered the field holds nothing: the dots are a
  placeholder, always eight, and say nothing about the length.
- The secret is in the field only while it is on show. Hiding it takes it
  out again (the field goes back to "blank keeps what is stored"), so
  showing it once more asks once more. Closing the editor discards it.
  Like every secret the app handles, it is an ordinary string in memory
  until then and is not wiped. The box that is out of sight is emptied
  when the other takes its place, so a secret on show is in one text box
  and one that was hidden again is in none.
- Saving while a stored password is on show writes the same password
  back. Nothing else about saving changed.
- With Vault ▸ Confirm It's You Before Unlocking switched off, showing a
  password asks nothing, as opening the vault asks nothing. That switch
  already meant "whoever is at this PC may use the vault"; it now also
  means they may read it. Its menu title does not say so; the README does.
- What is on show is on the screen: a screen recording, a shared screen or
  someone looking on sees it, it can be copied out of the field like any
  text, and a program that reads other programs' windows through UI
  Automation can read it (the end-to-end checks do). A password box gives
  such a program nothing; a text box gives it the text.
- The app's log gains one line for each showing: which secret ("the
  password of “web01”"), never what it is.

The testing aid for this (`--demo-secrets`) does nothing in a run against
the user's own store. There is no aid that shows a secret: the checks
press the eye.

*Seen (2026-12-03, on the dev PC, against the fixture):* in all three
editors, with the requirement off as every unattended run has it, the eye
showed what was stored and hid it again. **And with the requirement
switched on while the vault was open, the eye brought up the Windows
Security dialog before anything was shown**: both fields were still dots
while it was up. That is the part the Mac's review could only read in its
code. Nobody answered the dialog: a session cannot (see below), so that a
right answer shows the password, and a wrong one does not, rest on the
vault's own check, which is the same call.

*Found on the way:* the Windows Security dialog cannot be dismissed by a
program running as the user. Automation sees nothing inside it, keys
typed into it are ignored, a close message is ignored, and its process
cannot be ended. That is as it should be for a dialog that takes a
password, and it means the owner check cannot be answered or cancelled by
anything but a person.

### The clipboard's log

`%LOCALAPPDATA%\Toolbox\logs\remote-desktop-clipboard.log` records what
happens between this PC's clipboard and remote desktops, with the time of
each step, so that a paste that did not arrive can be explained
afterwards. It is always on. It is in the user's profile, readable as the
rest of it is; it is replaced by a fresh one past half a megabyte (one
previous file is kept), and is shown by View ▸ Remote Desktop ▸ Show
Clipboard Log, which opens File Explorer on it.

*What a line can hold:* fixed words; the number of a session (a counter
that starts over at every launch, not a host); Windows' count of changes
to the clipboard; what sort of thing this PC's clipboard holds, in one of
a few fixed words ("text", "files", "a picture", "nothing", or "something
that is neither"), read from the list of formats without opening the
clipboard; whether the pane had the keyboard; how often the Remote
Desktop control refused in a row, and the code of its refusal as a
number; and the two numbers a session ended with.

*What it never holds:* text from either clipboard, the length of any
text, the name or size of a file, the name or address of a host, a
username, the name of a clipboard format, or the control's words for a
failure (those may be anything, and may name a host; they go to the
app's own log, as before, and not into this one). The lines are written
in one place (`ClipboardSharing` and four lines in `RdpPane`); one test
compares them word for word for a whole exchange, with a refusal whose
words name a host and a file, and checks that neither appears.

*What the Windows app cannot log, which the Mac's does:* what the remote
desktop asked for and what was handed over. The Remote Desktop control
does that itself, and tells nobody. The log says what the app decided
(offered or not, and why not), what the control answered, and that
something was copied on the remote side.

*What is new on disk:* a record of when the clipboard was used in remote
desktop sessions and in which direction. There was none before. The app's
own log has carried "clipboard offered" lines with the connection's name
since 0.2.1; this one has no names.

### Offers the control refuses

The control may refuse to offer this PC's clipboard, or to hand over the
remote's. Until now the pane asked again five times a second for as long
as there was something to offer, and wrote a warning each time. It now
asks again after 1, 2, 4, 8 and 16 seconds and every 30 seconds after
that; a new copy on this PC is offered at once. This repeats what was
already tried and says nothing new to a host: what a host can ask for and
gets is unchanged (the 2026-11-20 addendum). No refusal has ever been
seen from the control; the rule comes from the Mac's, where a host's
refusal is the app's own to handle.

### The remote pointer, and the keys

Nothing changed in the app. Microsoft's control has always turned the
host's pointer shapes into the cursor and sent Ctrl+C and Ctrl+V as what
they are; the Mac's 0.5.1 and 0.6.0 built both. Checked against the Mac's
test server for the first time (it gained a scripted pointer and a log of
keys): the cursor over the pane was the host's two arrows, the arrow, and
no cursor, where the server sends each, and Ctrl+V arrived as Control and
V. The control also lets go of every modifier key on the host when the
pane is given the keyboard. What a host can do with the pointer is what
the Mac's addendum of 2026-12-02 says: hide it or show a misleading one,
over its own pane only. The control's limits on a pointer's size are
Microsoft's and were not looked at.

### The end-to-end tools

`make-rdp-server.ps1` now fetches the test server's two source files at
the Mac's 0.6.0 commit, each checked against a new SHA-256 digest, with
the same pinned IronRDP revision and lock file. `ui.ps1` gained `cursor`,
which moves the real pointer and reads which cursor Windows shows; it
presses nothing.

Not verified: any of this against a real Windows host; the owner check
answered before a password is shown (seen asked, not seen answered);
Windows Hello in place of the password dialog (not set up on the dev PC).

## Addendum — 2026-12-03, later: Toolbox 0.4.1 (the icon; the test tools and a copy in real use)

### The icon

The app has an icon now: the Mac app's picture, kept in the repository
(`app\Toolbox\Icon\AppIcon-1024.png`) with the `.ico` that
`tools\make-icon.ps1` makes from it. The script reads that one file and
writes that one file; it fetches nothing. The icon is a resource of
`Toolbox.exe` and of the installer, put there by the compiler and by Inno
Setup. Neither stores where the file came from: `package` still looks
through the program and the installer for the build machine's paths, and
found none.

An update now ends with one call to Windows, `SHChangeNotify` with
`SHCNE_ASSOCCHANGED` and nothing else in it, made by the copy that has
just put the new files in place. It names no file and carries no data;
it makes Windows draw icons afresh, as an installer's does. Without it a
shortcut to the program goes on showing the icon the program had before
(measured: see `Support\ShellIcons.cs`). It runs after the swap has
succeeded, cannot fail the update, and is not sent when nothing was
installed. Nothing about what an update is or which one is accepted has
changed (the 0.3.0 addendum).

### The test tools and a copy in real use

`tools\e2e\capture.ps1` and `tools\e2e\ui.ps1` took every process named
`Toolbox` for the copy under test. That was never true by design, only by
habit: nobody ran their own Toolbox while a check ran. On 2026-12-03
somebody did, and `capture.ps1` saved pictures of that copy's windows,
one of them its main window with its real sidebar, into `build\e2e\shots`
beside the fixture's. The folder is ignored by git and never left the PC.
One picture was looked at before the second process was noticed, a
message box saying the copy was up to date; the picture of the main
window was not, and all were deleted then. Nothing was pressed or typed:
`ui.ps1` had not been run yet. Had
it been, `invoke` and `setvalue` would have searched that copy's windows
too, and real keys would have gone to whichever Toolbox was in front.

Both scripts now take only copies started from the repository's `build`
folder, which is where every test copy lives (the dev build, the staged
packages, the scratch copies of the update checks), and say so when
there is none. `ui.ps1`'s test for "the app has the keyboard" counted
every WebView2 process on the PC and the Windows Security dialog as the
app's; it now counts WebView2 processes started by a test copy and no
system dialog (nothing typed into that dialog arrives anyway, and it
cannot be told whose it is). The scripts that stop copies already went by
path.

Residual: a copy somebody runs for real out of `build\` (the dev build
started with `tools\build.ps1 run`, which uses the real store) is a test
copy to these tools. `launch.ps1` stops a running copy of the build it
starts, as before.

### The installer check beside an installed copy

`tools\e2e\check-installer.ps1` installs and removes a copy, and so
refuses on a PC where Toolbox is installed: the installer that ships
would write over that copy's entry, and its uninstaller clears that
copy's downloaded updates. With `-Twin` (added after the 0.4.1 tag) it
runs there all the same, on an installer compiled from the same script
and files under another name and another AppId, made for the run. What
keeps the real copy out of it: the twin's entry under Installed apps,
its Start menu shortcut and the downloads folder its uninstaller clears
all follow from that name and AppId, the script refuses to go on if the
copy of `Toolbox.iss` it compiles still holds the real AppId, it
installs only into `build\e2e-install`, and it reads the real copy's
entry and shortcut before, in the middle and at the end and fails if
either moved. The twin is never handed out and is removed again by its
own uninstaller within the minute; a run that is stopped halfway leaves
"Toolbox Installer Test" under Installed apps, to be removed there. A
twin is not the file that ships: nothing runs that file on such a PC.

Not verified: the icon on the Start menu entry and on a pinned taskbar
button of an installed copy after it has updated itself (the shortcut in
an open File Explorer window was; the installed copy on the dev PC is its
user's and was not touched).

## Addendum — 2026-12-04: Toolbox 0.5.0 (reconnecting a session; which ends keep a pane; a workspace as a window of its own)

The Mac app's 0.6.1, brought over. A session can be connected again in
its pane (the menu of the strip above it, Pane ▸ Reconnect, and a
right-click anywhere in a pane whose session is over), sessions that end
without the user's doing keep their pane, and a tab dragged out of the
tab row is a window of its sessions only.

### Reconnecting

*Credentials are found again, not kept.* A reconnect goes through the
resolver a first connect goes through (`MainWindow.Connect`, shared by
opening and reconnecting), for the connection as it is saved at that
moment: a vault credential is read from the vault, which asks what the
vault asks (nothing while it is open), a 1Password item is fetched with
`op`, and a connection that asks every time asks again. No pane holds a
credential for the purpose. The change goes the other way:

- An SSH terminal kept the password or key it had connected with until
  its pane was closed. It now lets go of it when the session ends.
- A remote desktop's password is handed to Microsoft's control and was
  held there, in a pane whose session was over, until the pane was
  closed. The control of a session that ended is now taken away at once
  and destroyed a moment later (`RdpPane.RetireControl`); a reconnect
  makes a new one. The pane itself never kept the password.
- A file browser hands its credentials to the core and keeps none, as
  before.

*What Reconnect can reach.* On a host that has locked, a new connection
signs in and lands on the desktop, where the lock screen would have asked
for the password. That is the point of it, and it is what opening the
connection from the sidebar already did: whoever is at the PC with the
vault open can do either. The host's lock guards the host's own console
and connections that come without credentials; it never guarded against
the holder of the stored ones. With the vault's owner check on and the
vault locked, a reconnect asks as a first connect does.

*What a host can say.* A remote desktop that its host ends now stays on
screen with the reason. The reason is never the host's own text: the host
sends numbers, and what is shown is the sentence Microsoft's control has
for them (`GetErrorDescription`), or a fixed sentence of the app's. The
app's log gets the same sentence, on one line as every entry is; the
clipboard's log gets the two numbers, as before. Whether a pane closes by
itself is the host's to decide as it always was (it closes on the code
for a sign-out, on an older host's "the user asked", and for an SSH shell
that the host reports as ended); a host that keeps a pane open gains
nothing by it.

*The terminal before a new shell.* An SSH connection that goes away with
the shell still running is now reported as lost and its pane kept, where
it was taken for a logout and the tab closed. Before a reconnect the
terminal is sent a fixed sequence that switches off what a program in the
old session may have left on (the other screen, mouse reports, bracketed
paste, a scroll region); nothing of the old session decides what is sent,
and a test pins the sequence. A right-click in the terminal's page while
the session is over is passed to the app as a bare message ("menu") and
answered with the pane's own menu; the page is told only whether the
session is over. The page stays as it was otherwise: no new input from
the host reaches the app through it.

### A workspace as a window of its own

A tab dragged out of the row becomes a window that holds the same panes.
That changes what is drawn around a session and nothing about the
session: the panes are moved, not made again, and no session is
reconnected for it. Three things follow that concern this review.

- *Quitting still asks once, for everything.* The question before the
  app closes, and the one before an update restarts it, count the
  sessions of every workspace, the windows of their own included, and
  closing the app's window closes those windows too. A window of its own
  asks its own question when it is closed by itself.
- *The clipboard goes to the session in use, as before.* A remote
  desktop is offered this PC's clipboard only while its control has the
  keyboard and its window is the active one; that test looks at the
  window the pane is in, whichever it is.
- *A click belongs to the window on top.* Workspace windows can lie over
  the app's window. Which pane a click or a drop belongs to is decided by
  the window that is on top at that point (`PaneContainer.IsOnTopAt`),
  not by where a pane underneath happens to be: a connection dragged
  from the sidebar opens in the pane it was let go over, and nowhere
  else.

### The test tools

`servers.ps1 stop -Only <name>` and `start -Only <name>` end and start
one test server; they find it among the test servers by the port on its
command line (only processes started from this repository's folders, as
before). The RDP test server is now built from the Mac repository's
0.6.1 commit, each file checked against its SHA-256. `ui.ps1` brings the
window an element is in to the front before a real click, which is a
window of a test copy by the rule of 0.4.1. The unit tests set
`TOOLBOX_LOG_PATH` for themselves, so that nothing a test logs lands in
the log of a copy that is installed on the PC (until now the app's code
under test wrote to that log).

### Not verified

Anything against a real host. Above all which numbers a Windows host
makes the control report for which end of a session (a lock where the
host disconnects on lock, its idle limit, another logon taking the
session, Disconnect from the Start menu, a sign-out), and so which ends
leave the pane and which close it: the rule was run against IronRDP's
test server only, which ends a session by naming its reason and closing
the connection, and reaches the control as a broken connection with the
host's reason beside it. That a reconnect to a locked host lands on the
desktop. The owner check asked before a reconnect with the vault locked
(the fixture has it off, and a session cannot answer it).

## Addendum — 2026-12-09: Toolbox 0.6.3 (sessions as tabs of a pane; a tab dragged to split; several workspace windows)

The Mac's 0.6.2 and 0.6.3 brought over: every session is a tab, every pane
has a strip of tabs of its own, a dragged tab splits the window, the
toolbar has a search field, and a second workspace is a second window.
Nothing about how a session connects, where a secret is kept or what a
host is told has changed; the core is untouched. What changed is where
sessions are on screen, and four things follow from that which concern
this review.

### Sessions that share a place

The sessions of all tabs of a pane are in the pane at once, one over the
other, and all but one are hidden. A hidden session goes on running and
is laid out at its pane's size.

- *The keyboard does not stay behind in a session nobody sees.* When a
  tab is shown, the keyboard goes to its session if the tab was asked for,
  and also if the keyboard was in the session that stops showing
  (`PaneView.Select`). Without the second half a password typed after a
  tab change could go to the session behind. A session whose window is
  another program's (a local terminal) says for itself whether it has the
  keyboard (`IPaneContent.HasKeyboard`), since WPF does not see it there.
- *A session that goes away by itself does not move the keyboard while
  something is typed elsewhere in the window* (the sidebar's filter, the
  toolbar's search): `PaneView.Release` and `PaneContainer.KeyboardIsOurs`.
  Checked: two shells logged out by themselves while "web" was typed into
  the filter, and "web" is what the filter held.
- *The clipboard goes to the remote desktop in use, as before.* A remote
  desktop is offered this PC's clipboard only while its control has the
  keyboard and its window is the active one. A desktop behind another tab
  has neither: its control's window is hidden with it.
- *A tab's name is not the host's to choose.* An SSH tab is named after
  the connection; the title a remote shell sets is no longer shown
  anywhere. A local terminal's tab carries Windows Terminal's window
  title, cut and cleaned as before (`TerminalPane.CleanTitle`). The log's
  `tabs:` line holds these names, as its line about workspace tabs did
  since 0.3.0.

### Several windows

Every window of the app is now a workspace window: whole (menu, sidebar,
toolbar, panes), or showing its sessions only when it was made from a tab
taken out. File ▸ New Workspace opens a second whole one.

- *Closing asks for what it closes.* A window's close button asks about
  that window's sessions; the last window there is asks as quitting does,
  because the app ends with it. File ▸ Exit and an update that restarts
  the app ask once, for the sessions of every window, and then close all
  of them (`MainWindow.Quit`, `ConfirmRestartForUpdate`, `CloseAllForUpdate`).
  The app shuts down when its last window is gone and at no other time.
- *A drop belongs to the window on top*, as since 0.5.0: which pane a
  dragged tab or connection lands in is decided by the window that is on
  top at that point. A tab can now go from one window to another; it is
  found by its id among the app's own windows (`PaneContainer.TabFinder`)
  and nowhere else. Nothing is put on the Windows clipboard or handed to
  another program by a drag: drags are followed with the mouse captured,
  not with Windows' drag and drop.
- *A tab let go outside every window becomes a window; inside one,
  nothing.* The test is against the rectangles of the app's own visible
  windows. The small plate that follows the mouse and the highlight of a
  drop are windows that never take the mouse or the keyboard.
- *A prompt asked from the background* (a session that needs a password
  while another program is in front) is shown over the workspace that was
  in front last.

### The search field

The toolbar's field is the sidebar's filter a second time: it holds what
the filter holds and sends nothing anywhere. Return in either field moves
the keyboard into the list with the first connection found selected; a
first Return never connects by itself.

### The test tools

The new launch aids (`--demo-drop`, `--demo-drag-out`, `--demo-search`,
`--demo-new-workspace`, `--demo-move-tab`, `--demo-close-tab`,
`--demo-next-tab`, `--demo-terminal-from`, `--demo-toggle-sidebar`,
`--demo-window-size`) arrange tabs and windows and, where one names a
connection, open it as `--connect` does. None writes to the store or the
vault, types into a session or shows a secret, and none is needed outside
a test run. `ui.ps1` describes an element before it invokes it.

One check took two pictures of the screen itself, not of a window
(`capture.ps1 -Screen`, to see a drag in mid-air): the test window was in
front and each picture is of its rectangle, with a few pixels of whatever
lay beside it at the edge. Both were deleted after they were looked at.

### Not verified

Anything against a real host; above all several remote desktops side by
side, each asked for a new size when its pane changes size, and a remote
desktop behind another tab while it is resized. The look in Windows'
light mode (every picture was taken in dark mode). A display scaled to
200 %, which the dev PC usually has and did not have on the day (drops
and the place of a window made from a tab are worked out in device
pixels). A drag made by a hand: the drags were real mouse input, made by
the harness (press, 24 steps, release).
