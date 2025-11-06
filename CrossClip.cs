// CrossClip.cs
// C# 5.0, .NET Framework 4.x, single-file, no external dependencies
// Features:
// - Tray icon with Exit menu
// - HTTP server using HttpListener on http://127.0.0.1:18573/
// - GET /copy    -> returns two-line protocol: first line type ("string" or "image"), second line base64 content
// - POST /paste  -> accepts same two-line protocol, writes to Windows clipboard
// Build (tray app):    csc /nologo /optimize /platform:anycpu /target:winexe CrossClip.cs
// Build (console app): csc /nologo /optimize /platform:anycpu /target:exe    CrossClip.cs
// If URL ACL issue occurs, run (as admin):
//   netsh http add urlacl url=http://127.0.0.1:18573/ user=Everyone listen=yes

using System;
using System.IO;
using System.Text;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Imaging;

static class Config
{
    public const int Port = 18573;
}

static class CrossClipApp
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Hidden window to marshal clipboard work to UI thread
        using (ClipboardHost host = new ClipboardHost())
        using (NotifyIcon tray = new NotifyIcon())
        using (ContextMenu ctx = new ContextMenu())
        {
            tray.Icon = CreateTrayIcon();
            tray.Visible = true;
            tray.Text = "CrossClip (HTTP clipboard bridge)";

            MenuItem portMenu = new MenuItem("当前端口号：" + Config.Port);
            portMenu.Enabled = false;
            MenuItem exitMenu = new MenuItem("退出(&E)", delegate { Application.Exit(); });

            ctx.MenuItems.Add(portMenu);
            ctx.MenuItems.Add(exitMenu);
            tray.ContextMenu = ctx;

            // Start HTTP listener in background thread
            HttpServer server = new HttpServer("http://127.0.0.1:" + Config.Port + "/", host);
            server.Start();

            Application.ApplicationExit += delegate { server.Stop(); tray.Visible = false; };

            // Start message loop with the hidden host form
            Application.Run(host);
        }
    }

    static Icon CreateTrayIcon()
    {
        Bitmap bmp = new Bitmap(16, 16);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using (Brush b = new SolidBrush(Color.DodgerBlue))
            {
                g.FillRectangle(b, 3, 5, 10, 9);
            }
            using (Pen p = new Pen(Color.White))
            {
                g.DrawRectangle(p, 3, 5, 10, 9);
                g.DrawLine(p, 5, 8, 11, 8);
                g.DrawLine(p, 5, 10, 11, 10);
            }
            using (Brush b2 = new SolidBrush(Color.Silver))
            {
                g.FillRectangle(b2, 5, 2, 6, 4);
            }
            using (Pen p2 = new Pen(Color.White))
            {
                g.DrawRectangle(p2, 5, 2, 6, 4);
            }
        }
        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }
}

// Hidden form to own a UI thread handle and marshal clipboard operations
sealed class ClipboardHost : Form
{
    public ClipboardHost()
    {
        this.ShowInTaskbar = false;
        this.FormBorderStyle = FormBorderStyle.FixedToolWindow;
        this.StartPosition = FormStartPosition.Manual;
        this.Location = new Point(-2000, -2000);
        this.Size = new Size(1, 1);
        this.Load += delegate { this.Visible = false; };
    }

    // Runs clipboard read on UI thread, returns true if got data
    public bool TryReadClipboard(out string type, out byte[] data)
    {
        type = null; data = null;

        // Run synchronously on UI thread
        if (this.InvokeRequired)
        {
            object[] res = (object[])this.Invoke(new Func<object[]>(delegate { return ReadClipboardCore(); }));
            if (res != null)
            {
                type = (string)res[0];
                data = (byte[])res[1];
            }
            return type != null && data != null;
        }
        else
        {
            object[] res = ReadClipboardCore();
            if (res != null)
            {
                type = (string)res[0];
                data = (byte[])res[1];
            }
            return type != null && data != null;
        }
    }

    // Runs clipboard write on UI thread
    public bool TryWriteClipboard(string type, byte[] data)
    {
        if (type == null || data == null) return false;

        if (this.InvokeRequired)
        {
            return (bool)this.Invoke(new Func<bool>(delegate { return WriteClipboardCore(type, data); }));
        }
        else
        {
            return WriteClipboardCore(type, data);
        }
    }

    private object[] ReadClipboardCore()
    {
        // Retry a few times in case clipboard is temporarily locked
        for (int i = 0; i < 8; i++)
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    Image img = Clipboard.GetImage();
                    if (img != null)
                    {
                        using (var ms = new MemoryStream())
                        {
                            img.Save(ms, ImageFormat.Png); // normalize to PNG
                            return new object[] { "image", ms.ToArray() };
                        }
                    }
                }
                if (Clipboard.ContainsText())
                {
                    string s = Clipboard.GetText(TextDataFormat.UnicodeText);
                    if (s == null) s = "";
                    return new object[] { "string", Encoding.UTF8.GetBytes(s) };
                }
                // If neither, try to see if HTML/RTF exist and down-convert to text
                IDataObject dobj = null;
                try { dobj = Clipboard.GetDataObject(); } catch { }
                if (dobj != null)
                {
                    if (dobj.GetDataPresent(DataFormats.Html))
                    {
                        object html = dobj.GetData(DataFormats.Html);
                        if (html != null)
                        {
                            string hs = html as string;
                            if (hs != null)
                            {
                                // Strip tags roughly to plain text fallback (very simple)
                                string plain = StripHtmlToText(hs);
                                return new object[] { "string", Encoding.UTF8.GetBytes(plain) };
                            }
                        }
                    }
                    if (dobj.GetDataPresent(DataFormats.Rtf))
                    {
                        object rtf = dobj.GetData(DataFormats.Rtf);
                        if (rtf != null)
                        {
                            // As a simple fallback, return raw RTF text; consumer may still get content
                            string rs = rtf as string;
                            if (rs != null)
                                return new object[] { "string", Encoding.UTF8.GetBytes(rs) };
                        }
                    }
                }
            }
            catch
            {
                Thread.Sleep(60);
                continue;
            }
        }
        return null;
    }

    private bool WriteClipboardCore(string type, byte[] data)
    {
        string t = type.Trim().ToLowerInvariant();

        for (int i = 0; i < 8; i++)
        {
            try
            {
                if (t == "string" || t == "text")
                {
                    string s = Encoding.UTF8.GetString(data);
                    Clipboard.Clear();
                    Clipboard.SetText(s, TextDataFormat.UnicodeText);
                    return true;
                }
                else if (t == "image" || t == "png" || t == "jpeg" || t == "jpg" || t == "bmp")
                {
                    using (var ms = new MemoryStream(data))
                    using (var img = Image.FromStream(ms))
                    {
                        Clipboard.Clear();
                        Clipboard.SetImage(img);
                        return true;
                    }
                }
                else
                {
                    return false;
                }
            }
            catch
            {
                Thread.Sleep(60);
            }
        }
        return false;
    }

    private static string StripHtmlToText(string html)
    {
        if (html == null) return "";
        // Very crude fallback: remove tags and decode a few entities
        StringBuilder sb = new StringBuilder(html.Length);
        bool inTag = false;
        for (int i = 0; i < html.Length; i++)
        {
            char c = html[i];
            if (c == '<') { inTag = true; continue; }
            if (c == '>') { inTag = false; continue; }
            if (!inTag) sb.Append(c);
        }
        string s = sb.ToString();
        s = s.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
        return s;
    }
}

class HttpServer
{
    private readonly string _prefix;
    private readonly ClipboardHost _host;
    private HttpListener _listener;
    private Thread _thread;
    private volatile bool _running;

    public HttpServer(string prefix, ClipboardHost host)
    {
        _prefix = prefix;
        _host = host;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _listener = new HttpListener();
        _listener.IgnoreWriteExceptions = true;
        _listener.Prefixes.Add(_prefix);

        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            MessageBox.Show("无法启动 HTTP 监听。\n" +
                "原因: " + ex.Message + "\n" +
                "请尝试以管理员运行，或执行：\n" +
                "  netsh http add urlacl url=" + _prefix + " user=Everyone listen=yes",
                "CrossClip", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _running = false;
            return;
        }

        _thread = new Thread(ListenLoop);
        _thread.IsBackground = true;
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        try { if (_listener != null) _listener.Stop(); } catch { }
        try { if (_listener != null) _listener.Close(); } catch { }
        try { if (_thread != null && _thread.IsAlive) _thread.Join(500); } catch { }
    }

    private void ListenLoop()
    {
        while (_running)
        {
            HttpListenerContext ctx = null;
            try
            {
                ctx = _listener.GetContext();
                HandleRequest(ctx);
            }
            catch (ObjectDisposedException) { break; }
            catch (HttpListenerException) { if (!_running) break; }
            catch (Exception ex)
            {
                try
                {
                    if (ctx != null)
                        WriteError(ctx.Response, 500, "internal error: " + ex.Message);
                }
                catch { }
            }
        }
    }

    private void HandleRequest(HttpListenerContext context)
    {
        string path = context.Request.Url.AbsolutePath ?? "/";
        string method = context.Request.HttpMethod ?? "GET";

        if (path == "/copy" && method == "GET")
        {
            HandleCopy(context);
            return;
        }
        if (path == "/paste" && method == "POST")
        {
            HandlePaste(context);
            return;
        }

        WriteError(context.Response, 404, "not found");
    }

    private void HandleCopy(HttpListenerContext ctx)
    {
        string type = null;
        byte[] data = null;

        bool ok = _host.TryReadClipboard(out type, out data);
        if (!ok || type == null || data == null)
        {
            // 204 No Content
            WriteError(ctx.Response, 204, "no content");
            return;
        }

        string base64 = Convert.ToBase64String(data);
        string payload = type + "\n" + base64;

        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        HttpListenerResponse resp = ctx.Response;
        resp.StatusCode = 200;
        resp.ContentType = "text/plain; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        using (Stream s = resp.OutputStream)
        {
            s.Write(bytes, 0, bytes.Length);
        }
    }

    private void HandlePaste(HttpListenerContext ctx)
    {
        string body = null;
        using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
        {
            body = sr.ReadToEnd();
        }

        string type, base64;
        ParseTwoLine(body, out type, out base64);
        if (type == null || base64 == null)
        {
            WriteError(ctx.Response, 400, "invalid payload");
            return;
        }

        byte[] data;
        try { data = Convert.FromBase64String(base64); }
        catch
        {
            WriteError(ctx.Response, 400, "invalid base64");
            return;
        }

        bool ok = _host.TryWriteClipboard(type, data);
        if (!ok)
        {
            WriteError(ctx.Response, 500, "clipboard set failed");
            return;
        }

        WriteOk(ctx.Response, "ok");
    }

    private static void ParseTwoLine(string text, out string type, out string base64)
    {
        type = null; base64 = null;
        if (text == null) return;
        text = text.Replace("\r\n", "\n");
        int idx = text.IndexOf('\n');
        if (idx < 0)
        {
            type = text.Trim().ToLowerInvariant();
            base64 = "";
            return;
        }
        type = text.Substring(0, idx).Trim().ToLowerInvariant();
        base64 = text.Substring(idx + 1);
    }

    private static void WriteOk(HttpListenerResponse resp, string msg)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("OK\n" + msg);
        resp.StatusCode = 200;
        resp.ContentType = "text/plain; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        using (Stream s = resp.OutputStream) { s.Write(bytes, 0, bytes.Length); }
    }

    private static void WriteError(HttpListenerResponse resp, int code, string msg)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("ERROR\n" + msg);
        resp.StatusCode = code;
        resp.ContentType = "text/plain; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        using (Stream s = resp.OutputStream) { s.Write(bytes, 0, bytes.Length); }
    }
}