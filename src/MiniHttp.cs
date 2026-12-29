using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AIHub
{
    public class HttpReq
    {
        public string Method, Path;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
        public string BodyText { get { return Encoding.UTF8.GetString(Body); } }
    }

    public class HttpResp
    {
        public int Status = 200;
        public string ContentType = "application/json";
        public byte[] Body = new byte[0];
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public static HttpResp Json(string s) { return new HttpResp { Body = Encoding.UTF8.GetBytes(s) }; }
        public static HttpResp Code(int c, string text = "") { return new HttpResp { Status = c, ContentType = "text/plain", Body = Encoding.UTF8.GetBytes(text) }; }
    }

    /// <summary>Minimal HTTP/1.1 server bound to 127.0.0.1 only (no http.sys / URL ACL needed).</summary>
    public class MiniHttp
    {
        TcpListener listener;
        readonly Func<HttpReq, HttpResp> handler;
        public int Port { get; private set; }
        volatile bool running;

        public MiniHttp(Func<HttpReq, HttpResp> h) { handler = h; }

        public void Start(int port)
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "http-accept" }.Start();
        }

        public void Stop() { running = false; try { listener.Stop(); } catch { } }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); } catch { if (!running) return; continue; }
                new Thread(() => Serve(c)) { IsBackground = true, Name = "http-conn" }.Start();
            }
        }

        void Serve(TcpClient c)
        {
            try
            {
                c.NoDelay = true;
                using (c)
                using (var ns = c.GetStream())
                {
                    var bs = new BufferedStream(ns);
                    while (running)
                    {
                        var req = Read(bs);
                        if (req == null) break;
                        HttpResp resp;
                        try { resp = handler(req); }
                        catch (Exception ex) { resp = HttpResp.Code(500, ex.Message); }
                        Write(ns, resp);
                        string conn;
                        if (req.Headers.TryGetValue("Connection", out conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase)) break;
                    }
                }
            }
            catch { }
        }

        static string ReadLine(Stream s)
        {
            var ms = new MemoryStream();
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) return ms.Length == 0 ? null : Encoding.ASCII.GetString(ms.ToArray());
                if (b == '\n') break;
                if (b != '\r') ms.WriteByte((byte)b);
                if (ms.Length > 65536) throw new IOException("header too long");
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        static byte[] ReadExact(Stream s, int n)
        {
            var buf = new byte[n]; int off = 0;
            while (off < n) { int r = s.Read(buf, off, n - off); if (r <= 0) throw new IOException("eof"); off += r; }
            return buf;
        }

        static HttpReq Read(Stream s)
        {
            var first = ReadLine(s);
            while (first != null && first.Length == 0) first = ReadLine(s);
            if (first == null) return null;
            var parts = first.Split(' ');
            if (parts.Length < 2) return null;
            var req = new HttpReq { Method = parts[0].ToUpperInvariant(), Path = parts[1] };
            string line;
            while ((line = ReadLine(s)) != null && line.Length > 0)
            {
                int i = line.IndexOf(':');
                if (i > 0) req.Headers[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            string te, cl;
            if (req.Headers.TryGetValue("Transfer-Encoding", out te) && te.ToLowerInvariant().Contains("chunked"))
            {
                var ms = new MemoryStream();
                while (true)
                {
                    var sz = ReadLine(s); if (sz == null) break;
                    int semi = sz.IndexOf(';'); if (semi >= 0) sz = sz.Substring(0, semi);
                    int n = Convert.ToInt32(sz.Trim(), 16);
                    if (n == 0) { while (!string.IsNullOrEmpty(ReadLine(s))) { } break; }
                    var chunk = ReadExact(s, n); ms.Write(chunk, 0, n); ReadLine(s);
                }
                req.Body = ms.ToArray();
            }
            else if (req.Headers.TryGetValue("Content-Length", out cl))
            {
                int n = int.Parse(cl);
                if (n > 64 * 1024 * 1024) throw new IOException("body too large");
                req.Body = ReadExact(s, n);
            }
            return req;
        }

        static readonly Dictionary<int, string> Reasons = new Dictionary<int, string> {
            {200,"OK"},{202,"Accepted"},{204,"No Content"},{400,"Bad Request"},{403,"Forbidden"},{404,"Not Found"},{405,"Method Not Allowed"},{500,"Internal Server Error"} };

        static void Write(Stream s, HttpResp r)
        {
            string reason; if (!Reasons.TryGetValue(r.Status, out reason)) reason = "Status";
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(r.Status).Append(' ').Append(reason).Append("\r\n");
            if (r.Body.Length > 0 || r.Status == 200) sb.Append("Content-Type: ").Append(r.ContentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(r.Body.Length).Append("\r\n");
            foreach (var kv in r.Headers) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            sb.Append("\r\n");
            var h = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(h, 0, h.Length);
            if (r.Body.Length > 0) s.Write(r.Body, 0, r.Body.Length);
            s.Flush();
        }
    }
}
