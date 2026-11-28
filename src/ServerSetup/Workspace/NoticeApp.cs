using System.Text.Json;

namespace SIRemote.Workspace;

/// <summary>Entry point for <c>SIRemoteServer.exe --notice &lt;file&gt;</c>. Reads one <see cref="Notice"/> written by the monitor
/// and shows it in this person's session. A missing or invalid file shows nothing (a line is logged).</summary>
internal static class NoticeApp
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Run(string noticeFile)
    {
        var notice = Read(noticeFile);
        if (notice is null) return;
        try
        {
            using var form = new NoticeForm(notice);
            Application.Run(form);
        }
        catch (Exception e)
        {
            try { Log.Write($"notice: window error: {e.Message}"); } catch { }
        }
    }

    static Notice? Read(string file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            Log.Write("notice: no file given");
            return null;
        }
        try
        {
            if (!File.Exists(file))
            {
                Log.Write($"notice: file not found ({Path.GetFileName(file)})");
                return null;
            }
            var json = File.ReadAllText(file);
            var notice = JsonSerializer.Deserialize<Notice>(json, Json);
            if (notice is null || string.IsNullOrEmpty(notice.Title))
            {
                Log.Write("notice: file is empty or invalid");
                return null;
            }
            return notice;
        }
        catch (Exception e)
        {
            Log.Write($"notice: could not read the file: {e.Message}");
            return null;
        }
    }
}
