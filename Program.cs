using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace PhonePedals
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;
            return ServerHost.RunAsync(args).GetAwaiter().GetResult();
        }

        private static Assembly ResolveEmbeddedAssembly(object sender, ResolveEventArgs args)
        {
            string shortName = new AssemblyName(args.Name).Name + ".dll";
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, shortName);
            if (File.Exists(localPath))
            {
                return Assembly.LoadFrom(localPath);
            }

            Assembly self = Assembly.GetExecutingAssembly();
            string resName = self.GetManifestResourceNames()
                .FirstOrDefault(n => string.Equals(n, shortName, StringComparison.OrdinalIgnoreCase) ||
                                     n.EndsWith("." + shortName, StringComparison.OrdinalIgnoreCase));
            if (resName == null) return null;

            using (Stream s = self.GetManifestResourceStream(resName))
            {
                if (s == null) return null;
                byte[] data = new byte[s.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = s.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return Assembly.Load(data);
            }
        }
    }

    internal static class ServerHost
    {
        private const int Port = 27770;
        private static readonly object PadLock = new object();
        private static IXbox360Controller _controller;
        private static ViGEmClient _client;
        private static byte _gasByte;
        private static byte _brakeByte;
        private static DateTime _lastUpdateUtc = DateTime.UtcNow;
        private static int _activeWsCount;
        private static volatile bool _running = true;

        public static async Task<int> RunAsync(string[] args)
        {
            Console.Title = "PhonePedals";

            if (args != null && args.Any(a => string.Equals(a, "--setup", StringComparison.OrdinalIgnoreCase)))
            {
                return RunElevatedSetup() ? 0 : 1;
            }

            byte[] embeddedHtml = LoadEmbeddedResource("index.html");
            string diskHtmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "index.html");
            if (embeddedHtml == null && !File.Exists(diskHtmlPath))
            {
                Console.WriteLine("ERROR: index.html not found on disk or embedded resources.");
                WaitBeforeExit();
                return 1;
            }

            try
            {
                _client = new ViGEmClient();
                _controller = _client.CreateXbox360Controller();
                _controller.AutoSubmitReport = false;
                _controller.Connect();
                ResetPedals();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR connecting to ViGEmBus driver: " + ex.Message);
                Console.WriteLine("Please install ViGEmBus first:");
                Console.WriteLine("  https://github.com/nefarius/ViGEmBus/releases/latest");
                WaitBeforeExit();
                return 1;
            }

            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                _running = false;
            };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Cleanup();

            HttpListener listener = StartListenerWithSetupPrompt();
            if (listener == null)
            {
                Cleanup();
                WaitBeforeExit();
                return 1;
            }

            Console.WriteLine("Virtual Xbox 360 Controller connected (RightTrigger = Gas, LeftTrigger = Brake).");
            Console.WriteLine("Open one of these URLs in your phone browser (same Wi-Fi):");
            foreach (string ip in GetLanIPv4Addresses())
            {
                Console.WriteLine("  http://" + ip + ":" + Port + "/");
            }
            Console.WriteLine("Local test URL: http://127.0.0.1:" + Port + "/");
            Console.WriteLine("Press Ctrl+C to stop.");

            var watchdog = Task.Run(async () =>
            {
                while (_running)
                {
                    await Task.Delay(250);
                    lock (PadLock)
                    {
                        if ((_gasByte > 0 || _brakeByte > 0) &&
                            (DateTime.UtcNow - _lastUpdateUtc).TotalMilliseconds > 1200)
                        {
                            ResetPedalsLocked();
                        }
                    }
                }
            });

            while (_running)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                var unused = Task.Run(() => HandleRequestAsync(ctx, diskHtmlPath, embeddedHtml));
            }

            try { listener.Stop(); } catch { }
            await Task.WhenAny(watchdog, Task.Delay(300));
            Cleanup();
            return 0;
        }

        private static HttpListener StartListenerWithSetupPrompt()
        {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://+:" + Port + "/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException hex)
            {
                if (hex.ErrorCode == 5 && !Console.IsInputRedirected)
                {
                    Console.WriteLine("First-time setup needs Administrator permission to allow Wi-Fi access on port " + Port + ".");
                    Console.Write("Grant Windows URL & Firewall access now? [Y/n]: ");
                    string ans = (Console.ReadLine() ?? "").Trim();
                    if (ans.Length == 0 || ans.StartsWith("y", StringComparison.OrdinalIgnoreCase))
                    {
                        if (RunElevatedSetup())
                        {
                            var retry = new HttpListener();
                            retry.Prefixes.Add("http://+:" + Port + "/");
                            try
                            {
                                retry.Start();
                                return retry;
                            }
                            catch (Exception retryEx)
                            {
                                Console.WriteLine("ERROR starting HTTP server after setup: " + retryEx.Message);
                                return null;
                            }
                        }
                    }
                }
                Console.WriteLine("ERROR starting HTTP server on port " + Port + ": " + hex.Message);
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR starting HTTP server on port " + Port + ": " + ex.Message);
                return null;
            }
        }

        private static bool RunElevatedSetup()
        {
            string cmd =
                "netsh http delete urlacl url=http://+:" + Port + "/ >nul 2>&1 & " +
                "netsh http add urlacl url=http://+:" + Port + "/ user=Everyone & " +
                "netsh advfirewall firewall delete rule name=\"ETS2 Phone Pedals (TCP " + Port + ")\" >nul 2>&1 & " +
                "netsh advfirewall firewall add rule name=\"ETS2 Phone Pedals (TCP " + Port + ")\" dir=in action=allow protocol=TCP localport=" + Port + " profile=private";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c " + cmd,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Setup cancelled or failed: " + ex.Message);
                return false;
            }
        }

        private static void WaitBeforeExit()
        {
            if (!Console.IsInputRedirected)
            {
                Console.WriteLine("Press any key to exit...");
                try { Console.ReadKey(true); } catch { }
            }
        }

        private static byte[] LoadEmbeddedResource(string fileName)
        {
            Assembly self = Assembly.GetExecutingAssembly();
            string resName = self.GetManifestResourceNames()
                .FirstOrDefault(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase) ||
                                     n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
            if (resName == null) return null;

            using (Stream s = self.GetManifestResourceStream(resName))
            {
                if (s == null) return null;
                byte[] data = new byte[s.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = s.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return data;
            }
        }

        private static async Task HandleRequestAsync(HttpListenerContext ctx, string diskHtmlPath, byte[] embeddedHtml)
        {
            string path = ctx.Request.Url.AbsolutePath;
            try
            {
                if (path == "/ws" && ctx.Request.IsWebSocketRequest)
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null);
                    await HandleWebSocketAsync(wsCtx.WebSocket);
                    return;
                }

                if (path == "/health")
                {
                    byte g, b;
                    lock (PadLock) { g = _gasByte; b = _brakeByte; }
                    byte[] json = Encoding.UTF8.GetBytes(
                        string.Format(CultureInfo.InvariantCulture,
                            "{{\"ok\":true,\"gas\":{0},\"brake\":{1},\"clients\":{2}}}",
                            g, b, _activeWsCount));
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.Headers["Cache-Control"] = "no-store";
                    ctx.Response.ContentLength64 = json.Length;
                    await ctx.Response.OutputStream.WriteAsync(json, 0, json.Length);
                    ctx.Response.Close();
                    return;
                }

                byte[] html = File.Exists(diskHtmlPath) ? File.ReadAllBytes(diskHtmlPath) : embeddedHtml;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.ContentLength64 = html.Length;
                await ctx.Response.OutputStream.WriteAsync(html, 0, html.Length);
                ctx.Response.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private static async Task HandleWebSocketAsync(WebSocket ws)
        {
            int count = Interlocked.Increment(ref _activeWsCount);
            Console.WriteLine("Phone connected (active clients: " + count + ")");
            byte[] buf = new byte[256];
            try
            {
                while (_running && ws.State == WebSocketState.Open)
                {
                    var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                        break;
                    }
                    string msg = Encoding.UTF8.GetString(buf, 0, res.Count).Trim();
                    int comma = msg.IndexOf(',');
                    if (comma > 0)
                    {
                        double gasVal, brakeVal;
                        if (double.TryParse(msg.Substring(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture, out gasVal) &&
                            double.TryParse(msg.Substring(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out brakeVal))
                        {
                            SetPedals(gasVal, brakeVal);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                int left = Interlocked.Decrement(ref _activeWsCount);
                if (left <= 0)
                {
                    ResetPedals();
                }
                Console.WriteLine("Phone disconnected (active clients: " + Math.Max(0, left) + ")");
                try { ws.Dispose(); } catch { }
            }
        }

        private static void SetPedals(double gas, double brake)
        {
            if (gas < 0) gas = 0; else if (gas > 1) gas = 1;
            if (brake < 0) brake = 0; else if (brake > 1) brake = 1;
            byte gb = (byte)Math.Round(gas * 255.0);
            byte bb = (byte)Math.Round(brake * 255.0);
            lock (PadLock)
            {
                _lastUpdateUtc = DateTime.UtcNow;
                if (_controller == null) return;
                if (gb == _gasByte && bb == _brakeByte) return;
                _gasByte = gb;
                _brakeByte = bb;
                _controller.SetSliderValue(Xbox360Slider.RightTrigger, gb);
                _controller.SetSliderValue(Xbox360Slider.LeftTrigger, bb);
                _controller.SubmitReport();
            }
        }

        private static void ResetPedals()
        {
            lock (PadLock) { ResetPedalsLocked(); }
        }

        private static void ResetPedalsLocked()
        {
            _gasByte = 0;
            _brakeByte = 0;
            if (_controller == null) return;
            try
            {
                _controller.SetSliderValue(Xbox360Slider.RightTrigger, 0);
                _controller.SetSliderValue(Xbox360Slider.LeftTrigger, 0);
                _controller.SubmitReport();
            }
            catch { }
        }

        private static void Cleanup()
        {
            lock (PadLock)
            {
                ResetPedalsLocked();
                try { if (_controller != null) _controller.Disconnect(); } catch { }
                try { if (_client != null) _client.Dispose(); } catch { }
                _controller = null;
                _client = null;
            }
        }

        private static IEnumerable<string> GetLanIPv4Addresses()
        {
            var ips = new List<string>();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        ips.Add(ua.Address.ToString());
                    }
                }
            }
            return ips.Distinct();
        }
    }
}
