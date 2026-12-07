using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class SwitchChromeProfile
{
    private const string ExtensionId = "hmhgkbclkneaiacflpoibnaahmpbckoe";
    private const string PathPrefix = "/__chrome_profile_switch__/";
    private const int MaxMessageSize = 262144;
    private const int HandoffTimeout = 14000;
    private static readonly JavaScriptSerializer Json =
        new JavaScriptSerializer { MaxJsonLength = MaxMessageSize };

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] != "chrome-extension://" + ExtensionId + "/")
            return 1;

        using (var input = new BinaryReader(Console.OpenStandardInput()))
        using (var output = new BinaryWriter(Console.OpenStandardOutput()))
        {
            try
            {
                // A one-shot caller closes stdin after the reply; a port sends more frames.
                while (true)
                {
                    int length;
                    try { length = input.ReadInt32(); }
                    catch (EndOfStreamException) { return 0; }
                    if (length <= 0 || length > MaxMessageSize)
                        return 1;

                    byte[] payload = input.ReadBytes(length);
                    if (payload.Length != length)
                        return 1;

                    Request request = Json.Deserialize<Request>(Encoding.UTF8.GetString(payload));
                    Reply reply = HandleRequest(args, request);
                    byte[] response = Encoding.UTF8.GetBytes(Json.Serialize(reply));
                    output.Write(response.Length);
                    output.Write(response);
                    output.Flush();
                }
            }
            catch (IOException) { return 1; }
            catch (ArgumentException) { return 1; }
            catch (InvalidOperationException) { return 1; }
        }
    }

    private static Reply HandleRequest(string[] args, Request request)
    {
        if (request == null)
            return Failure("缺少切换请求。");

        switch (request.operation)
        {
            case "identify":
                return IdentifyRoute(args);
            case "identify-source":
                string source = ChromeProfiles.Identify(args, ChromeProfiles.ListRegularProfiles());
                return source == null ? Failure("无法识别当前 Chrome 个人资料。") : new Reply { ok = true, source = source };
            case "open":
            case "switch":
            case "launch":
                return OpenInOtherProfile(request);
            case "claim":
            case "confirm":
                return ReplyToSource(ExtensionId, request);
            default:
                return Failure("请重新加载切换扩展。");
        }
    }

    private static Reply IdentifyRoute(string[] args)
    {
        string[] profiles = ChromeProfiles.ListRegularProfiles();
        string source = ChromeProfiles.Identify(args, profiles);
        if (ChromeProfiles.FindBrowser() == null) return Failure("找不到 Chrome。");
        return ResolveRoute(source, profiles);
    }

    private static Reply ResolveRoute(string source, string[] profiles)
    {
        if (!profiles.Contains(source) || !ChromeProfiles.HasSharedExtension(source, ExtensionId))
            return Failure("无法识别当前 Chrome 个人资料。");

        string[] alternatives = profiles.Where(profile =>
            profile != source && ChromeProfiles.HasSharedExtension(profile, ExtensionId)).ToArray();
        if (alternatives.Length != 1)
            return Failure(alternatives.Length == 0
                ? "请先在另一份 Chrome 个人资料中加载同一扩展。"
                : "多份资料已加载此扩展，请只保留需要互切的两份。");

        return new Reply { ok = true, source = source, target = alternatives[0] };
    }

    private static Reply OpenInOtherProfile(Request request)
    {
        Uri page;
        if (!Uri.TryCreate(request.url, UriKind.Absolute, out page))
            return Failure("无法读取标签页地址。");

        string chromePath = ChromeProfiles.FindBrowser();
        string[] profiles = ChromeProfiles.ListRegularProfiles();
        if (chromePath == null) return Failure("找不到 Chrome。");
        if (request.operation != "launch")
        {
            Reply route = ResolveRoute(request.source, profiles);
            if (!route.ok) return route;
            request.target = route.target;
        }
        else if (request.source == request.target ||
            !profiles.Contains(request.source) || !profiles.Contains(request.target) ||
            !ChromeProfiles.HasSharedExtension(request.target, ExtensionId))
            return Failure("找不到另一份已加载此扩展的 Chrome 个人资料。");

        bool oneWay = request.operation == "open";
        if (oneWay && CanLaunchDirectly(page, request.url))
        {
            try
            {
                using (var launcher = Process.Start(ChromeCommand(chromePath, request.target, request.url)))
                {
                    // The current Chrome instance owns the user-data directory. Its short-lived
                    // launcher exits after forwarding the command, even when opening a new profile.
                    if (launcher == null || !launcher.WaitForExit(8000) || launcher.ExitCode != 0)
                        return Failure("Chrome 未能处理打开请求，原标签页已保留。");
                }
                return new Reply { ok = true };
            }
            catch (Win32Exception) { return Failure("Chrome 启动失败，原标签页已保留。"); }
        }

        string path = PathPrefix + Guid.NewGuid().ToString("N");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string markerUrl = "http://127.0.0.1:" + port + path;
            var launch = ChromeCommand(chromePath, request.target, markerUrl);
            // Only a handoff started by this host may ask the receiver to contact a port.
            using (var active = new EventWaitHandle(false, EventResetMode.ManualReset,
                HandoffName(port, path.Substring(PathPrefix.Length))))
            {
                using (Process.Start(launch)) { }
                return WaitForTarget(listener, path, ExtensionId, request.url, oneWay);
            }
        }
        catch (SocketException)
        {
            return Failure("无法启动本机切换连接。");
        }
        catch (Win32Exception)
        {
            return Failure("Chrome 未能打开目标个人资料。");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static bool CanLaunchDirectly(Uri page, string url)
    {
        // Chrome restricts internal URLs on the command line. Leave those, very long URLs
        // and strings needing special Windows argument escaping to the extension transport.
        bool supported = page.Scheme == Uri.UriSchemeHttp || page.Scheme == Uri.UriSchemeHttps ||
            page.Scheme == Uri.UriSchemeFile || url == "about:blank";
        return supported && url.Length <= 30000 && url.IndexOf('"') < 0 &&
            !url.EndsWith("\\", StringComparison.Ordinal) && !url.Any(Char.IsControl);
    }

    private static ProcessStartInfo ChromeCommand(string chromePath, string target, string url)
    {
        return new ProcessStartInfo
        {
            FileName = chromePath,
            Arguments = "--profile-directory=\"" + target +
                "\" --ignore-profile-directory-if-not-exists -- \"" + url + "\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    private static Reply WaitForTarget(TcpListener listener, string path, string receiver, string url, bool oneWay)
    {
        var elapsed = Stopwatch.StartNew();
        bool claimed = false;
        var clients = new Dictionary<Socket, PendingRequest>();
        try
        {
            while (elapsed.ElapsedMilliseconds < HandoffTimeout)
            {
                // Chrome can preconnect without sending a request. Only read ready
                // sockets so an idle connection cannot hold up claim or confirm.
                var ready = clients.Keys.ToList();
                ready.Add(listener.Server);
                int remaining = Math.Max(0, HandoffTimeout - (int)elapsed.ElapsedMilliseconds);
                Socket.Select(ready, null, null, remaining * 1000);
                foreach (var socket in ready)
                {
                    if (socket == listener.Server)
                    {
                        var client = listener.AcceptSocket();
                        if (clients.Count >= 32) { client.Dispose(); continue; }
                        client.SendTimeout = 800;
                        client.NoDelay = true;
                        clients.Add(client, new PendingRequest());
                        continue;
                    }

                    try
                    {
                        string line;
                        if (!clients[socket].Read(socket, out line)) continue;
                        using (var stream = new NetworkStream(socket))
                        {
                            if (line == "GET " + path)
                                SendHttp(stream, "200 OK", "text/html", "<meta charset=utf-8><title>切换个人资料</title><body>正在打开网页…</body>");
                            else if (!claimed && line == "POST " + path + "/claim/" + receiver)
                            {
                                SendHttp(stream, "200 OK", "application/json", Json.Serialize(new Reply { ok = true, url = url, oneWay = oneWay }));
                                if (oneWay) return new Reply { ok = true };
                                claimed = true;
                            }
                            else if (claimed && line == "POST " + path + "/confirm/" + receiver)
                            {
                                SendHttp(stream, "200 OK", "application/json", "{\"ok\":true}");
                                return new Reply { ok = true };
                            }
                            else if (line != null)
                                SendHttp(stream, "404 Not Found", "text/plain", "");
                        }
                    }
                    catch (IOException) { }
                    catch (SocketException) { }
                    clients.Remove(socket);
                    socket.Dispose();
                }
            }
            return Failure("目标资料未确认打开。请检查两边的扩展是否已加载。");
        }
        finally
        {
            foreach (var socket in clients.Keys) socket.Dispose();
        }
    }

    private sealed class PendingRequest
    {
        private readonly byte[] header = new byte[16384];
        private int length;

        // A complete or closed request can be removed. Partial headers stay in the select loop.
        internal bool Read(Socket socket, out string line)
        {
            line = null;
            int start = Math.Max(0, length - 3);
            int count = socket.Receive(header, length, header.Length - length, SocketFlags.None);
            if (count == 0) return true;
            length += count;
            for (int i = start; i + 3 < length; i++)
            {
                if (header[i] != 13 || header[i + 1] != 10 || header[i + 2] != 13 || header[i + 3] != 10) continue;
                string first = Encoding.ASCII.GetString(header, 0, Array.IndexOf(header, (byte)13, 0, length));
                int version = first.LastIndexOf(" HTTP/", StringComparison.Ordinal);
                line = version < 0 ? "" : first.Substring(0, version);
                return true;
            }
            return length == header.Length;
        }
    }

    private static void SendHttp(NetworkStream stream, string status, string type, string body)
    {
        byte[] data = Encoding.UTF8.GetBytes(body);
        string headers = "HTTP/1.1 " + status + "\r\nContent-Type: " + type +
            "; charset=utf-8\r\nContent-Length: " + data.Length +
            "\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'" +
            "\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        byte[] head = Encoding.ASCII.GetBytes(headers);
        stream.Write(head, 0, head.Length);
        stream.Write(data, 0, data.Length);
    }

    private static string HandoffName(int port, string token)
    {
        return @"Local\ChromeProfileSwitch." + port + "." + token;
    }

    private static Reply ReplyToSource(string caller, Request request)
    {
        Guid token;
        if (request.port < 1 || request.port > 65535 ||
            !Guid.TryParseExact(request.token, "N", out token))
            return Failure("切换请求已失效。");

        string tokenText = token.ToString("N");
        EventWaitHandle active;
        if (!EventWaitHandle.TryOpenExisting(HandoffName(request.port, tokenText), out active))
            return Failure("切换请求已失效。");
        active.Dispose();

        string endpoint = "http://127.0.0.1:" + request.port + PathPrefix + tokenText +
            "/" + request.operation + "/" + caller;
        try
        {
            var post = WebRequest.CreateHttp(endpoint);
            post.Method = "POST";
            post.ContentLength = 0;
            post.AllowAutoRedirect = false;
            post.Proxy = null;
            post.KeepAlive = false;
            post.Timeout = 2200;
            post.ReadWriteTimeout = 2200;
            using (var response = post.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                return Json.Deserialize<Reply>(reader.ReadToEnd());
            }
        }
        catch (WebException)
        {
            return Failure("切换请求已失效或发给了另一份资料。");
        }
    }

    private static Reply Failure(string error)
    {
        return new Reply { error = error };
    }

    public sealed class Request
    {
        public string operation { get; set; }
        public string url { get; set; }
        public string source { get; set; }
        public string target { get; set; }
        public string token { get; set; }
        public int port { get; set; }
    }

    public sealed class Reply
    {
        public bool ok { get; set; }
        public bool oneWay { get; set; }
        public string error { get; set; }
        public string url { get; set; }
        public string source { get; set; }
        public string target { get; set; }
    }
}
