namespace RevoHelper.App.Presentation;

/// <summary>How a page's latest status is shown: quietly under its title, or in full above its content.</summary>
public enum PageStatusKind
{
    /// <summary>Nothing has been read yet.</summary>
    Waiting,
    /// <summary>The page has read its state. The line under the title gives the key facts, not "read successfully".</summary>
    Ready,
    /// <summary>What the last action did, when it worked.</summary>
    Done,
    /// <summary>Something failed, was refused or could not be confirmed, or the user still has to do something.</summary>
    Attention
}

public sealed record PageStatus(string Text, PageStatusKind Kind);
