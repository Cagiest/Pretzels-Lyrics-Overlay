// What's playing, from Windows' media controls (the same source as the volume flyout and lock screen): any
// player that shows up there (Spotify, browsers, Apple Music, VLC, ...). Run by media.js; prints one JSON
// line per update on stdout:
//   {"type":"state","app","title","artist","album","playing","pos","at","dur"}   about every 250 ms
//   {"type":"cover","key","data"}                                               when the song's picture changes
//   {"type":"none"}                                                             nothing is playing anywhere
// pos and dur are seconds; at is when Windows last updated pos (Unix ms), so the position can be counted on.
// key is app|title|artist, the same for the state and its cover.
//
// Built with the C# compiler that comes with Windows (.NET Framework 4), see build.cmd; no other runtime needed.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

static class MediaHelper
{
    static string Esc(string s)
    {
        if (s == null) return "";
        var b = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\r': b.Append("\\r"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4")); else b.Append(c);
                    break;
            }
        }
        return b.ToString();
    }

    static string Num(double v) { return double.IsNaN(v) || double.IsInfinity(v) ? "0" : v.ToString("0.###", CultureInfo.InvariantCulture); }

    static void Say(string json)
    {
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }

    // waits for one of Windows' operations (no .NET bridge: it would need the Windows SDK to build)
    static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
    {
        var until = DateTime.UtcNow.AddSeconds(4);
        while (op.Status == Windows.Foundation.AsyncStatus.Started)
        {
            if (DateTime.UtcNow > until) { op.Cancel(); throw new TimeoutException(); }
            Thread.CurrentThread.Join(5); // waits while letting Windows deliver its messages (needed on this thread)
        }
        if (op.Status != Windows.Foundation.AsyncStatus.Completed) throw new InvalidOperationException("failed");
        return op.GetResults();
    }

    static string ReadCover(IRandomAccessStreamReference reference)
    {
        IRandomAccessStreamWithContentType stream = Wait(reference.OpenReadAsync());
        ulong size = stream.Size;
        if (size == 0 || size > 8 * 1024 * 1024) return null;
        var reader = new DataReader(stream);
        uint got = Wait(reader.LoadAsync((uint)size));
        var bytes = new byte[got];
        reader.ReadBytes(bytes);
        if (bytes.Length == 0) return null;
        string type = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "image/jpeg" : "image/png";
        return "data:" + type + ";base64," + Convert.ToBase64String(bytes);
    }

    [STAThread]
    static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        // (stops when the app that started it goes away: writing then fails)
        GlobalSystemMediaTransportControlsSessionManager manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
        string lastSong = "", lastCover = "";
        GlobalSystemMediaTransportControlsSessionMediaProperties props = null;
        DateTime propsAt = DateTime.MinValue;
        GlobalSystemMediaTransportControlsSession propsFor = null;

        while (true)
        {
            try
            {
                var session = manager.GetCurrentSession();
                if (session == null)
                {
                    if (lastSong != "") { Say("{\"type\":\"none\"}"); lastSong = ""; }
                }
                else
                {
                    var timeline = session.GetTimelineProperties();
                    var playback = session.GetPlaybackInfo();
                    // the song's details change rarely: asked for once a second
                    if (props == null || propsFor != session || (DateTime.UtcNow - propsAt).TotalMilliseconds > 1000)
                    {
                        props = Wait(session.TryGetMediaPropertiesAsync());
                        propsAt = DateTime.UtcNow;
                        propsFor = session;
                    }
                    string app = session.SourceAppUserModelId ?? "";
                    string key = app + "|" + props.Title + "|" + props.Artist;
                    bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    Say("{\"type\":\"state\",\"app\":\"" + Esc(app) + "\",\"title\":\"" + Esc(props.Title) + "\",\"artist\":\"" + Esc(props.Artist)
                        + "\",\"album\":\"" + Esc(props.AlbumTitle) + "\",\"playing\":" + (playing ? "true" : "false")
                        + ",\"pos\":" + Num(timeline.Position.TotalSeconds) + ",\"at\":" + timeline.LastUpdatedTime.ToUnixTimeMilliseconds()
                        + ",\"dur\":" + Num((timeline.EndTime - timeline.StartTime).TotalSeconds) + "}");
                    lastSong = key;
                    if (key != lastCover && props.Thumbnail != null)
                    {
                        lastCover = key;
                        try
                        {
                            string data = ReadCover(props.Thumbnail);
                            if (data != null) Say("{\"type\":\"cover\",\"key\":\"" + Esc(key) + "\",\"data\":\"" + data + "\"}");
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (IOException) { return 0; } // nobody is reading any more
            catch (Exception) { props = null; }
            Thread.CurrentThread.Join(250);
        }
    }
}
