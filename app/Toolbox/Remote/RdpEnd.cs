namespace Toolbox.Remote;

/// <summary>How a remote desktop session came to its end.</summary>
internal enum RdpEndKind
{
    /// <summary>
    /// The end was meant: the user signed out on the host, or the session
    /// was closed on this side. Nothing is left to come back to, and the
    /// pane closes by itself.
    /// </summary>
    Meant,

    /// <summary>
    /// The host ended the session in good order for a reason of its own: a
    /// time limit, another connection taking the session over, an
    /// administrator, Disconnect chosen in the session. The pane stays, with
    /// the reason in it, to be connected again.
    /// </summary>
    ByHost,

    /// <summary>
    /// The connection could not be made, or it broke. The pane stays with
    /// what went wrong.
    /// </summary>
    Failed,
}

/// <summary>
/// Reads the two numbers Microsoft's control gives when a session is over
/// (<c>IMsTscAxEvents::OnDisconnected</c> and
/// <c>ExtendedDisconnectReason</c>). The rule is the Mac app's: only an end
/// that was meant closes the pane. Up to 0.4.1 a session its host ended for
/// any ordinary reason closed its tab as a sign-out does, and nothing was
/// left to reconnect.
/// </summary>
internal static class RdpEnd
{
    // What OnDisconnected reports for an ordinary end. Everything else is a
    // failure with a number of its own.
    public const int ReasonLocal = 1;
    public const int ReasonRemoteByUser = 2;
    public const int ReasonByServer = 3;

    // The extended reason: what the host said about the end, if it said
    // anything. The ones that are a host ending a session in good order:
    // an administrator's tool disconnected it (1) or signed its user out
    // (2), the idle time limit (3), the time allowed for signing in (4),
    // another connection took the session (5), Disconnect was chosen in
    // the session (11), and the user signed out (12). The others are
    // complaints: no memory, no licence, a protocol error.
    public const int ExtendedNone = 0;
    public const int ExtendedApiDisconnect = 1;
    public const int ExtendedApiLogoff = 2;
    public const int ExtendedIdleTimeout = 3;
    public const int ExtendedLogonTimeout = 4;
    public const int ExtendedReplacedByOtherConnection = 5;
    public const int ExtendedRpcDisconnectByUser = 11;
    public const int ExtendedLogoffByUser = 12;

    /// <param name="reason">What the control's disconnect event carried.</param>
    /// <param name="extended">The control's extended reason at that moment.</param>
    /// <param name="wasLive">Whether the session had come up: an end before that is a connection that failed.</param>
    public static RdpEndKind Kind(int reason, int extended, bool wasLive)
    {
        if (!wasLive) return RdpEndKind.Failed;
        // Closed on this side.
        if (reason == ReasonLocal) return RdpEndKind.Meant;
        // Signed out, with the host's word for it. What the host says counts
        // before how the connection went down: a host that names its reason
        // and hangs up at once, without the goodbye that should follow,
        // reaches the control as a connection that broke, with the reason
        // beside it.
        if (extended == ExtendedLogoffByUser) return RdpEndKind.Meant;
        // All an older host says about a sign-out is that the user asked.
        if (reason == ReasonRemoteByUser && extended == ExtendedNone) return RdpEndKind.Meant;
        if (extended is ExtendedApiDisconnect or ExtendedApiLogoff or ExtendedIdleTimeout or ExtendedLogonTimeout
            or ExtendedReplacedByOtherConnection or ExtendedRpcDisconnectByUser)
        {
            return RdpEndKind.ByHost;
        }
        // An ordinary goodbye with nothing, or something else, said about it.
        if (reason is ReasonRemoteByUser or ReasonByServer) return RdpEndKind.ByHost;
        return RdpEndKind.Failed;
    }

    /// <summary>
    /// What the pane says about an end that leaves it on screen.
    /// <paramref name="description"/> is the control's own sentence for the
    /// two numbers: the host sends numbers, never words of its own.
    /// </summary>
    public static string Text(RdpEndKind kind, string? description, string? lastError, int reason)
    {
        var words = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (kind == RdpEndKind.ByHost) return words ?? "The host ended the session.";
        return "Disconnected: " + (words ?? lastError ?? $"The connection ended (code {reason}).");
    }
}
