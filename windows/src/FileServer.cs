using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LanWebcam.VirtualCamera
{
    public sealed class FileServer : IDisposable
    {
        private readonly string _shareDir;
        private int _port;
        private readonly string _deviceName;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private volatile bool _stopped;
        private readonly byte[] _pageBytes;

        public FileServer(string shareDir, int port, byte[] pageBytes)
        {
            _shareDir = shareDir;
            _port = port;
            _deviceName = Environment.MachineName;
            _pageBytes = pageBytes;
            Directory.CreateDirectory(_shareDir);
        }

        public int Port { get { return _port; } }
        public string ShareDir { get { return _shareDir; } }
        public bool IsRunning { get { return _running; } }

        public List<string> LanAddresses()
        {
            List<string> result = new List<string>();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties props = ni.GetIPProperties();
                foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = addr.Address.ToString();
                    if (ip.StartsWith("127.")) continue;
                    if (ip.StartsWith("169.254.")) continue;
                    result.Add(ip);
                }
            }
            result.Sort(new Comparison<string>(delegate(string a, string b)
            {
                return Rank(a) - Rank(b);
            }));
            // de-duplicate
            List<string> unique = new List<string>();
            foreach (string ip in result)
            {
                if (!unique.Contains(ip)) unique.Add(ip);
            }
            return unique;
        }

        private static int Rank(string ip)
        {
            if (ip.StartsWith("192.168.")) return 0;
            if (ip.StartsWith("10.")) return 1;
            if (ip.StartsWith("172."))
            {
                string[] parts = ip.Split('.');
                if (parts.Length >= 2)
                {
                    int second;
                    if (int.TryParse(parts[1], out second) && second >= 16 && second <= 31) return 2;
                }
            }
            return 3;
        }

        public bool Start()
        {
            for (int p = _port; p <= _port + 10; p++)
            {
                try
                {
                    TcpListener candidate = new TcpListener(IPAddress.Any, p);
                    candidate.Start();
                    _listener = candidate;
                    _port = p;
                    _stopped = false;
                    _running = true;
                    _thread = new Thread(RunLoop);
                    _thread.IsBackground = true;
                    _thread.Name = "FileServer";
                    _thread.Start();
                    return true;
                }
                catch
                {
                    try { if (_listener != null) _listener.Stop(); } catch { }
                    _listener = null;
                }
            }
            _running = false;
            return false;
        }

        public void Stop()
        {
            _stopped = true;
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            if (_thread != null)
            {
                try { _thread.Join(3000); } catch { }
                _thread = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void RunLoop()
        {
            while (!_stopped)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    if (_stopped) break;
                    continue;
                }
                TcpClient c = client;
                ThreadPool.QueueUserWorkItem(delegate(object _) { HandleClient(c); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 30000;
                using (NetworkStream stream = client.GetStream())
                {
                    ProcessRequest(stream);
                }
            }
            catch
            {
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private void ProcessRequest(NetworkStream stream)
        {
            // Read request line + headers
            string requestLine = ReadLine(stream);
            if (string.IsNullOrEmpty(requestLine)) return;
            string[] parts = requestLine.Split(new[] { ' ' }, 3);
            if (parts.Length < 2) { WriteSimple(stream, 400, "Bad Request"); return; }
            string method = parts[0].ToUpperInvariant();
            string target = parts[1];

            // headers
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                string line = ReadLine(stream);
                if (line == null) return;
                if (line.Length == 0) break;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                headers[name] = value;
            }

            Uri uri;
            try
            {
                // target may be origin-form; make absolute against a dummy host
                uri = new Uri("http://localhost" + target);
            }
            catch
            {
                WriteSimple(stream, 400, "Bad Request");
                return;
            }
            string path = Uri.UnescapeDataString(uri.AbsolutePath);
            string query = uri.Query;

            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                WriteBytes(stream, 200, "text/html; charset=utf-8", _pageBytes);
                return;
            }

            if (method == "GET" && path == "/api/info")
            {
                List<string> addresses = LanAddresses();
                List<string> urls = new List<string>();
                foreach (string ip in addresses) urls.Add("http://" + ip + ":" + _port);
                StringBuilder sb = new StringBuilder();
                sb.Append("{\"device\":\"").Append(JsonEscape(_deviceName)).Append("\"");
                sb.Append(",\"port\":").Append(_port);
                sb.Append(",\"addresses\":[");
                for (int i = 0; i < addresses.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("\"").Append(JsonEscape(addresses[i])).Append("\"");
                }
                sb.Append("],\"urls\":[");
                for (int i = 0; i < urls.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append("\"").Append(JsonEscape(urls[i])).Append("\"");
                }
                sb.Append("]}");
                WriteBytes(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(sb.ToString()));
                return;
            }

            if (method == "GET" && path == "/api/files")
            {
                WriteBytes(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(BuildFilesJson()));
                return;
            }

            if (method == "PUT" && path == "/api/upload")
            {
                HandleUpload(stream, headers, query);
                return;
            }

            if (method == "GET" && path.StartsWith("/files/"))
            {
                string name = path.Substring("/files/".Length);
                HandleDownload(stream, name);
                return;
            }

            if (method == "DELETE" && path.StartsWith("/api/files/"))
            {
                string name = path.Substring("/api/files/".Length);
                HandleDelete(stream, name);
                return;
            }

            WriteSimple(stream, 404, "Not Found");
        }

        private string BuildFilesJson()
        {
            List<FileInfo> files = new List<FileInfo>();
            try
            {
                DirectoryInfo dir = new DirectoryInfo(_shareDir);
                foreach (FileInfo fi in dir.GetFiles())
                {
                    if (fi.Name.StartsWith(".")) continue;
                    if (fi.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                    files.Add(fi);
                }
            }
            catch { }
            files.Sort(delegate(FileInfo a, FileInfo b)
            {
                return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            });

            StringBuilder sb = new StringBuilder();
            sb.Append("{\"files\":[");
            for (int i = 0; i < files.Count; i++)
            {
                if (i > 0) sb.Append(",");
                FileInfo fi = files[i];
                sb.Append("{\"name\":\"").Append(JsonEscape(fi.Name)).Append("\"");
                sb.Append(",\"size\":").Append(fi.Length);
                sb.Append(",\"mtime\":").Append(fi.LastWriteTimeUtc.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds.ToString("F0"));
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private void HandleUpload(NetworkStream stream, Dictionary<string, string> headers, string query)
        {
            // parse name from query
            string nameParam = null;
            if (!string.IsNullOrEmpty(query))
            {
                string q = query.TrimStart('?');
                foreach (string pair in q.Split('&'))
                {
                    int eq = pair.IndexOf('=');
                    string key = eq >= 0 ? pair.Substring(0, eq) : pair;
                    string val = eq >= 0 ? pair.Substring(eq + 1) : "";
                    if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                    {
                        nameParam = Uri.UnescapeDataString(val.Replace('+', ' '));
                        break;
                    }
                }
            }

            string clean = CleanName(nameParam);
            bool hasLength = false;
            int contentLength = 0;
            string lengthHeader;
            if (headers.TryGetValue("Content-Length", out lengthHeader))
            {
                if (!int.TryParse(lengthHeader, out contentLength) || contentLength < 0)
                {
                    WriteUploadError(stream, 400, "Bad Content-Length");
                    return;
                }
                hasLength = true;
            }

            string tmp = Path.Combine(_shareDir, ".upload-" + Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[64 * 1024];
                    if (hasLength)
                    {
                        // Content-Length: 0 is a valid empty file. Do not wait for close.
                        int remaining = contentLength;
                        while (remaining > 0)
                        {
                            int toRead = Math.Min(buffer.Length, remaining);
                            int r = stream.Read(buffer, 0, toRead);
                            if (r <= 0) throw new IOException("Connection closed");
                            fs.Write(buffer, 0, r);
                            remaining -= r;
                        }
                    }
                    else
                    {
                        // No Content-Length: read until the client closes the stream.
                        while (true)
                        {
                            int r = stream.Read(buffer, 0, buffer.Length);
                            if (r <= 0) break;
                            fs.Write(buffer, 0, r);
                        }
                    }
                }
                string finalName = UniqueName(_shareDir, clean);
                string finalPath = Path.Combine(_shareDir, finalName);
                if (File.Exists(finalPath)) File.Delete(finalPath);
                File.Move(tmp, finalPath);
                FileInfo fi = new FileInfo(finalPath);
                string resp = "{\"ok\":true,\"file\":{\"name\":\"" + JsonEscape(finalName) +
                    "\",\"size\":" + fi.Length +
                    ",\"mtime\":" + fi.LastWriteTimeUtc.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds.ToString("F0") + "}}";
                WriteBytes(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp));
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                WriteUploadError(stream, 500, "Upload failed: " + ex.Message);
            }
        }

        private static void WriteUploadError(NetworkStream stream, int status, string message)
        {
            string json = "{\"ok\":false,\"error\":\"" + JsonEscape(message) + "\"}";
            WriteBytes(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
        }

        private void HandleDownload(NetworkStream stream, string name)
        {
            name = CleanName(name);
            if (name.StartsWith(".")) { WriteSimple(stream, 400, "Bad Request"); return; }
            string path = Path.Combine(_shareDir, name);
            if (!File.Exists(path)) { WriteSimple(stream, 404, "Not Found"); return; }
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists) { WriteSimple(stream, 404, "Not Found"); return; }

            string ascii = name;
            foreach (char ch in Path.GetInvalidFileNameChars()) ascii = ascii.Replace(ch, '_');
            // keep ascii printable
            StringBuilder asciiSb = new StringBuilder();
            foreach (char ch in ascii)
            {
                if (ch >= 0x20 && ch <= 0x7e) asciiSb.Append(ch);
                else asciiSb.Append('_');
            }
            ascii = asciiSb.ToString().Replace("\"", "");

            StringBuilder headers = new StringBuilder();
            headers.Append("HTTP/1.1 200 OK\r\n");
            headers.Append("Content-Type: application/octet-stream\r\n");
            headers.Append("Content-Length: ").Append(fi.Length).Append("\r\n");
            headers.Append("Content-Disposition: attachment; filename=\"").Append(ascii).Append("\"; filename*=UTF-8''").Append(Uri.EscapeDataString(name)).Append("\r\n");
            headers.Append("Cache-Control: no-store\r\n");
            headers.Append("Connection: close\r\n");
            headers.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);

            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    stream.Write(buffer, 0, read);
                    stream.Flush();
                }
            }
        }

        private void HandleDelete(NetworkStream stream, string name)
        {
            name = CleanName(name);
            if (name.StartsWith(".")) { WriteSimple(stream, 400, "Bad Request"); return; }
            string path = Path.Combine(_shareDir, name);
            if (!File.Exists(path)) { WriteSimple(stream, 404, "Not Found"); return; }
            try
            {
                File.Delete(path);
                WriteBytes(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"));
            }
            catch
            {
                WriteSimple(stream, 500, "Delete Failed");
            }
        }

        private static string CleanName(string raw)
        {
            if (raw == null) raw = "";
            string name = raw.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            StringBuilder sb = new StringBuilder();
            foreach (char ch in name)
            {
                if (ch < 0x20) continue;
                if (ch == '<' || ch == '>' || ch == ':' || ch == '"' || ch == '|' || ch == '?' || ch == '*') continue;
                sb.Append(ch);
            }
            name = sb.ToString().Trim();
            while (name.StartsWith(".")) name = name.TrimStart('.');
            // Windows drops trailing dots and spaces, so remove them here.
            name = name.TrimEnd('.', ' ');
            if (name.Length == 0) name = "file";
            if (IsReservedDeviceName(name)) name = "_" + name;
            if (name.Length > 180)
            {
                string ext = Path.GetExtension(name);
                name = name.Substring(0, 180 - ext.Length) + ext;
            }
            return name;
        }

        private static bool IsReservedDeviceName(string name)
        {
            string stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            stem = stem.TrimEnd(' ');
            if (string.Equals(stem, "CON", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, "PRN", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, "AUX", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, "NUL", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (stem.Length == 4 &&
                (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                 stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                stem[3] >= '1' && stem[3] <= '9')
            {
                return true;
            }
            return false;
        }

        private static string UniqueName(string dir, string name)
        {
            string path = Path.Combine(dir, name);
            if (!File.Exists(path)) return name;
            string ext = Path.GetExtension(name);
            string stem = name.Substring(0, name.Length - ext.Length);
            for (int i = 1; ; i++)
            {
                string candidate = stem + " (" + i + ")" + ext;
                if (!File.Exists(Path.Combine(dir, candidate))) return candidate;
            }
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                        {
                            sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static string ReadLine(NetworkStream stream)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    if (sb.Length == 0) return null;
                    return sb.ToString();
                }
                if (b == '\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r')
                    {
                        sb.Length = sb.Length - 1;
                    }
                    return sb.ToString();
                }
                if (sb.Length >= 8192) throw new IOException("Header too long");
                sb.Append((char)b);
            }
        }

        private static void WriteSimple(NetworkStream stream, int status, string text)
        {
            string statusText;
            switch (status)
            {
                case 200: statusText = "OK"; break;
                case 400: statusText = "Bad Request"; break;
                case 404: statusText = "Not Found"; break;
                case 413: statusText = "Payload Too Large"; break;
                case 500: statusText = "Internal Server Error"; break;
                default: statusText = "Error"; break;
            }
            byte[] body = Encoding.UTF8.GetBytes(text);
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(statusText).Append("\r\n");
            sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(header, 0, header.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static void WriteBytes(NetworkStream stream, int status, string contentType, byte[] body)
        {
            string statusText = status == 200 ? "OK" : "Error";
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(statusText).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(header, 0, header.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }
    }
}
