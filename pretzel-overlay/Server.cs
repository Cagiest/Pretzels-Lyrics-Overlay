// Listens on http://127.0.0.1:8766 for the LiquidCloud userscript's POST /state (JSON), and POST /spotify (the
// track open in Spotify's web player, from LiquidCloud there). Only those: a web page
// can't send a JSON post here without a CORS preflight, which is never answered. A tiny HTTP reader on a socket
// (Windows' own HTTP listener would need admin rights for 127.0.0.1).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Pretzel
{
    class Server
    {
        readonly int port;
        readonly Func<Dictionary<string, object>, string> handle; // runs on the UI thread, returns the reply JSON
        readonly Func<Dictionary<string, object>, string> spotify; // POST /spotify: the track open in Spotify's web player
        readonly SynchronizationContext ui;

        public Server(int port, Func<Dictionary<string, object>, string> handle, Func<Dictionary<string, object>, string> spotify)
        {
            this.port = port;
            this.handle = handle;
            this.spotify = spotify;
            ui = SynchronizationContext.Current;
        }

        public bool Start()
        {
            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
            }
            catch (SocketException) { return false; } // in use: every other player still works
            new Thread(() =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); } catch (Exception) { return; }
                    ThreadPool.QueueUserWorkItem(_ => Serve(client));
                }
            }) { IsBackground = true, Name = "server" }.Start();
            return true;
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    // headers
                    var head = new StringBuilder();
                    var buffer = new MemoryStream();
                    int b, length = 0;
                    while ((b = stream.ReadByte()) >= 0)
                    {
                        buffer.WriteByte((byte)b);
                        if (buffer.Length > 16384) return;
                        int n = (int)buffer.Length;
                        var bytes = buffer.GetBuffer();
                        if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10) break;
                    }
                    var lines = Encoding.ASCII.GetString(buffer.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string request = lines[0];
                    string contentType = "";
                    foreach (var line in lines)
                    {
                        int colon = line.IndexOf(':');
                        if (colon < 0) continue;
                        string name = line.Substring(0, colon).Trim().ToLowerInvariant(), value = line.Substring(colon + 1).Trim();
                        if (name == "content-length") int.TryParse(value, out length);
                        if (name == "content-type") contentType = value;
                    }
                    bool isSpotify = request.StartsWith("POST /spotify ");
                    if (!(request.StartsWith("POST /state ") || isSpotify) || contentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0 || length <= 0 || length > 4000000)
                    {
                        Reply(stream, "404 Not Found", "");
                        return;
                    }
                    var body = new byte[length];
                    int read = 0;
                    while (read < length)
                    {
                        int got = stream.Read(body, read, length - read);
                        if (got <= 0) return;
                        read += got;
                    }
                    Dictionary<string, object> data;
                    try { data = Json.ReadObject(Encoding.UTF8.GetString(body)); } catch (Exception) { Reply(stream, "400 Bad Request", ""); return; }
                    string reply = "{}";
                    if (isSpotify) ui.Send(_ => reply = spotify(data), null);
                    else
                    {
                        ui.Send(_ => reply = handle(data), null);
                        // "hold": the userscript sends its next update as soon as this reply arrives (a background
                        // tab's timers are slowed, network replies aren't), so the reply waits that long first
                        double hold = data.Num("hold");
                        if (hold > 0) Thread.Sleep((int)Math.Min(hold, 1000));
                    }
                    Reply(stream, "200 OK", reply);
                }
                catch (Exception) { }
            }
        }

        static void Reply(Stream stream, string status, string json)
        {
            var body = Encoding.UTF8.GetBytes(json);
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
        }
    }
}
