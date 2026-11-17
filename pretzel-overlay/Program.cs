// Start: one copy at a time (starting it again brings the overlays back and opens the settings), the WebView2
// library and pages unpacked from inside the .exe, then the app.
//   PRETZEL_TEST=1   a second copy beside the real one: own settings, port 8767, developer tools on
//   PRETZEL_TEST=2   a third (own settings, port 8768)
//   PRETZEL_WEB=dir  use the pages in dir instead of the ones inside the .exe (for working on them)
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace Pretzel
{
    static class Program
    {
        public static bool Test { get; private set; }
        public static int TestSlot { get; private set; }   // PRETZEL_TEST=2: a second test copy (port 8768), e.g. to try Listen together
        public static string WebFolder { get; private set; }

        [STAThread]
        static void Main()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string name = new AssemblyName(e.Name).Name;
                using (var stream = typeof(Program).Assembly.GetManifestResourceStream("lib/" + name + ".dll"))
                {
                    if (stream == null) return null;
                    var bytes = new byte[stream.Length];
                    stream.Read(bytes, 0, bytes.Length);
                    return Assembly.Load(bytes);
                }
            };
            Run();
        }

        [MethodImpl(MethodImplOptions.NoInlining)] // so the WebView2 library is only looked for after the resolver is in place
        static void Run()
        {
            string slot = Environment.GetEnvironmentVariable("PRETZEL_TEST");
            Test = slot == "1" || slot == "2";
            TestSlot = Test ? int.Parse(slot) : 0;
            string suffix = !Test ? "" : TestSlot == 1 ? " (test)" : " (test2)";
            string id = "PretzelsLyricsOverlay" + (!Test ? "" : TestSlot == 1 ? ".test" : ".test2");

            using (var single = new Mutex(true, @"Local\" + id, out bool first))
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + id + ".show"))
            {
                if (!first) { wake.Set(); return; }

                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), App.Name + suffix);
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.Name + suffix);
                string unpacked = Path.Combine(local, "app-" + App.Version);
                Unpack(unpacked);
                // settings from before the rename ("Lyrics Overlay") come along once
                try
                {
                    string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lyrics Overlay", "settings.json");
                    string now = Path.Combine(data, "settings.json");
                    if (!Test && !File.Exists(now) && File.Exists(old)) { Directory.CreateDirectory(data); File.Copy(old, now); }
                }
                catch (Exception) { }
                WebFolder = Environment.GetEnvironmentVariable("PRETZEL_WEB") is string dev && Directory.Exists(dev) ? dev : Path.Combine(unpacked, "web");
                Microsoft.Web.WebView2.Core.CoreWebView2Environment.SetLoaderDllFolderPath(unpacked);

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var app = new App(Test, WebFolder, data, Path.Combine(local, "WebView2"));

                // a second start: bring the overlays back and open the settings
                var ui = SynchronizationContext.Current;
                new Thread(() =>
                {
                    while (true)
                    {
                        wake.WaitOne();
                        ui.Post(_ => app.BringBack(), null);
                    }
                }) { IsBackground = true }.Start();

                Application.Run(app);
            }
        }

        // the pages and WebView2's loader, from inside the .exe to a folder of their own (once per version)
        static void Unpack(string folder)
        {
            var assembly = typeof(Program).Assembly;
            foreach (var name in assembly.GetManifestResourceNames())
            {
                string target;
                if (name.StartsWith("web/")) target = Path.Combine(folder, "web", name.Substring(4));
                else if (name == "lib/WebView2Loader.dll") target = Path.Combine(folder, "WebView2Loader.dll");
                else continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var from = assembly.GetManifestResourceStream(name))
                    {
                        var bytes = new byte[from.Length];
                        from.Read(bytes, 0, bytes.Length);
                        if (File.Exists(target) && new FileInfo(target).Length == bytes.Length && name.EndsWith(".dll")) continue; // in use by another copy
                        File.WriteAllBytes(target, bytes);
                    }
                }
                catch (IOException) { }
            }
        }
    }
}
