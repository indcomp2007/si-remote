namespace SIRemote.Workspace;

// Shared data for the windows that appear in a person's session (E4–E8). The monitor (SYSTEM) writes one JSON file per notice into
// <DataDir>\notices\<id>.json and starts "SIRemoteServer.exe --notice <that file>" in the person's session; NoticeApp reads it and shows it.
// Contract: docs/CONTRACT-1.6-windows.md §4.

/// <summary>What one notice window says and does.</summary>
public sealed class Notice
{
    public int V { get; set; } = 1;
    public string Id { get; set; } = "";                 // 12 hex characters, also the file name
    public int SessionId { get; set; }                   // the Remote Desktop session it is shown in
    public string Kind { get; set; } = "message";        // message | hours-warning | hours-over | access-changed | not-available | pc-not-allowed | blocked | info
    public string Icon { get; set; } = "chat";           // chat | clock | signout | lock | pc | info
    public string Title { get; set; } = "";              // the big heading, e.g. "Message from your administrator"
    public string Text { get; set; } = "";               // the body
    public string Meta { get; set; } = "";               // small grey line under the text, e.g. "Solution Infotech  ·  6:32 pm"
    public string Pc { get; set; } = "";                 // a PC name shown highlighted inside Text (pc-not-allowed)
    public int Seconds { get; set; }                     // length of the countdown; 0 = no countdown
    public string CountdownLabel { get; set; } = "";     // "Signed out in" | "Signing out in" (shown before the time)
    public string Button { get; set; } = "OK";           // text of the main button: "OK" or "Sign out now"
    public bool SignOutAtEnd { get; set; }               // sign the person out when the countdown ends or the button is pressed
    public bool ShowBar { get; set; }                    // draw a shrinking bar next to the time (access-changed)
    public bool Closable { get; set; } = true;           // false hides the X in the title bar
    public DateTime EndsAt { get; set; }                 // local server time at which the countdown ends (set by the monitor; Seconds is only for display fall-back)
}

/// <summary>What the workspace shell needs to know about one person. Written by the monitor, read by the shell. Never trusted for security.</summary>
public sealed class WorkspaceFile
{
    public int V { get; set; } = 1;
    public string Sid { get; set; } = "";
    public string Account { get; set; } = "";             // DOMAIN\name
    public string User { get; set; } = "";               // name only, shown in "Welcome, accounts1"
    public string Company { get; set; } = "";             // heading; never empty (falls back to the server's name)
    public bool ShowNotice { get; set; } = true;          // "Your use of this server is recorded."
    public string Style { get; set; } = "centre";         // centre | side
    public int Revision { get; set; }
    public string OpenAtSignIn { get; set; } = "";        // tile id or empty
    public List<SIRemote.Monitor.WorkspaceApp> Tiles { get; set; } = new();   // the person's tiles, in order, resolved from the catalog
    public List<SIRemote.Monitor.FolderShare> Folders { get; set; } = new();  // folders shown as drives
    public bool Transfer { get; set; } = true;            // 2.6 (FILES+PRINT): may this person's PC share its transfer folder (the "My PC" tile of the Files window)
}
