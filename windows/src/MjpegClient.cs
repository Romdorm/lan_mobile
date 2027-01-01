using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LanWebcam.VirtualCamera
{
    public sealed class MjpegException : Exception
    {
        public MjpegException(string message) : base(message)
        {
        }

        public MjpegException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    /// <summary>Turns the address shown by the phone app into an MJPEG stream URL.</summary>
    public static class StreamAddress
    {
        public static Uri Normalize(string input)
        {
            if (input == null || input.Trim().Length == 0)
            {
                throw new ArgumentException("Введите адрес телефона.");
            }

            string text = input.Trim();
            if (text.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                text = "http://" + text;
            }

            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri))
            {
                throw new ArgumentException("Некорректный адрес телефона.");
            }
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Поддерживается только адрес http://.");
            }
            if (string.IsNullOrEmpty(uri.Host))
            {
                throw new ArgumentException("В адресе нет имени или IP-адреса телефона.");
            }

            string path = uri.AbsolutePath;
            bool rewrite = path.Length == 0 || path == "/" || path == "/embed" || path == "/index.html";
            if (rewrite)
            {
                UriBuilder builder = new UriBuilder(uri);
                builder.Path = "/stream";
                builder.Query = "";
                return builder.Uri;
            }
            return uri;
        }
    }

    /// <summary>
    /// Small HTTP client for the phone's multipart MJPEG stream. It reads one
    /// JPEG frame at a time into a reusable buffer.
    /// </summary>
    public sealed class MjpegStream : IDisposable
    {
        private const int MaxFrameSize = 20 * 1024 * 1024;
        private const int MaxHeaderLineLength = 8192;

        private readonly TcpClient _client;
        private readonly BufferedStream _reader;
        private readonly string _boundary;
        private byte[] _frameBuffer;
        private int _disposed;

        private MjpegStream(TcpClient client, BufferedStream reader, string boundary)
        {
            _client = client;
            _reader = reader;
            _boundary = boundary;
        }

        public byte[] FrameBuffer
        {
            get { return _frameBuffer; }
        }

        public static MjpegStream Connect(Uri uri, int timeoutMs)
        {
            if (uri == null) throw new ArgumentNullException("uri");
            TcpClient client = new TcpClient();
            try
            {
                IAsyncResult connectResult = client.BeginConnect(uri.Host, uri.Port, null, null);
                if (!connectResult.AsyncWaitHandle.WaitOne(timeoutMs, false))
                {
                    client.Close();
                    throw new MjpegException("Не удалось подключиться к " + uri.Authority + ": телефон не отвечает.");
                }
                client.EndConnect(connectResult);
                client.NoDelay = true;

                NetworkStream network = client.GetStream();
                network.ReadTimeout = 10000;
                network.WriteTimeout = 5000;

                string path = uri.PathAndQuery;
                if (string.IsNullOrEmpty(path)) path = "/";
                string request =
                    "GET " + path + " HTTP/1.1\r\n" +
                    "Host: " + uri.Authority + "\r\n" +
                    "User-Agent: LanWebcamVirtualCam/1.0\r\n" +
                    "Accept: multipart/x-mixed-replace, image/jpeg, */*\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] requestBytes = Encoding.ASCII.GetBytes(request);
                network.Write(requestBytes, 0, requestBytes.Length);
                network.Flush();

                BufferedStream reader = new BufferedStream(network, 64 * 1024);
                string statusLine = ReadLine(reader);
                if (statusLine == null)
                {
                    throw new MjpegException("Телефон закрыл соединение.");
                }
                if (statusLine.IndexOf(" 200 ", StringComparison.Ordinal) < 0)
                {
                    throw new MjpegException("Телефон ответил: " + statusLine.Trim());
                }

                string boundary = null;
                while (true)
                {
                    string line = ReadLine(reader);
                    if (line == null) throw new MjpegException("Телефон закрыл соединение.");
                    if (line.Length == 0) break;
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = line.Substring(0, colon).Trim();
                    if (!string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    boundary = ParseBoundary(line.Substring(colon + 1));
                }

                if (string.IsNullOrEmpty(boundary))
                {
                    throw new MjpegException("Поток не является MJPEG: не найден boundary.");
                }
                return new MjpegStream(client, reader, boundary);
            }
            catch (MjpegException)
            {
                client.Close();
                throw;
            }
            catch (Exception ex)
            {
                client.Close();
                throw new MjpegException("Ошибка подключения: " + ex.Message, ex);
            }
        }

        /// <summary>Reads the next JPEG frame and returns its length in FrameBuffer.</summary>
        public int ReadFrame()
        {
            while (true)
            {
                string line = ReadLine(_reader);
                if (line == null) throw new MjpegException("Поток завершён.");
                if (line.Length == 0) continue;

                string boundaryLine = "--" + _boundary;
                if (!line.StartsWith(boundaryLine, StringComparison.Ordinal))
                {
                    if (line.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new MjpegException("Неожиданная граница MJPEG-потока.");
                    }
                    continue;
                }
                if (line.EndsWith("--", StringComparison.Ordinal))
                {
                    throw new MjpegException("Поток завершён.");
                }

                int contentLength = -1;
                while (true)
                {
                    string header = ReadLine(_reader);
                    if (header == null) throw new MjpegException("Поток завершён.");
                    if (header.Length == 0) break;
                    int colon = header.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = header.Substring(0, colon).Trim();
                    if (!string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    int parsed;
                    if (int.TryParse(header.Substring(colon + 1).Trim(), out parsed))
                    {
                        contentLength = parsed;
                    }
                }

                if (contentLength <= 0 || contentLength > MaxFrameSize)
                {
                    throw new MjpegException("Некорректный размер кадра в потоке.");
                }

                if (_frameBuffer == null || _frameBuffer.Length < contentLength)
                {
                    int size = _frameBuffer == null ? 256 * 1024 : _frameBuffer.Length;
                    while (size < contentLength)
                    {
                        size *= 2;
                    }
                    if (size > MaxFrameSize) size = MaxFrameSize;
                    _frameBuffer = new byte[size];
                }

                ReadExact(_reader, _frameBuffer, contentLength);

                // The phone sends CRLF after the JPEG bytes and then the next boundary.
                int first = _reader.ReadByte();
                int second = _reader.ReadByte();
                if (first != '\r' || second != '\n')
                {
                    throw new MjpegException("Некорректный разделитель кадров MJPEG.");
                }
                return contentLength;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                _reader.Close();
            }
            catch
            {
            }
            try
            {
                _client.Close();
            }
            catch
            {
            }
        }

        private static string ParseBoundary(string contentType)
        {
            string[] parts = contentType.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (!part.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase)) continue;
                string boundary = part.Substring("boundary=".Length).Trim();
                if (boundary.Length >= 2 && boundary[0] == '"' && boundary[boundary.Length - 1] == '"')
                {
                    boundary = boundary.Substring(1, boundary.Length - 2);
                }
                return boundary;
            }
            return null;
        }

        private static string ReadLine(Stream stream)
        {
            StringBuilder builder = new StringBuilder();
            while (true)
            {
                int value = stream.ReadByte();
                if (value < 0)
                {
                    return builder.Length == 0 ? null : builder.ToString();
                }
                if (value == '\n')
                {
                    if (builder.Length > 0 && builder[builder.Length - 1] == '\r')
                    {
                        builder.Length = builder.Length - 1;
                    }
                    return builder.ToString();
                }
                if (builder.Length >= MaxHeaderLineLength)
                {
                    throw new MjpegException("Слишком длинная строка в MJPEG-потоке.");
                }
                builder.Append((char)value);
            }
        }

        private static void ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) throw new MjpegException("Поток завершён.");
                offset += read;
            }
        }
    }
}
