using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using LanWebcam.VirtualCamera;

namespace LanWebcam.Tests
{
    /// <summary>
    /// Test helper: serves a local MJPEG stream with test frames and runs the
    /// real VirtualCamEngine so an external DirectShow consumer (ffmpeg) can
    /// verify the virtual camera end to end.
    /// </summary>
    internal static class HeadlessStreamer
    {
        private static volatile bool _running = true;
        private static byte[][] _frames;

        private static int Main(string[] args)
        {
            int seconds = 20;
            if (args.Length > 0) int.TryParse(args[0], out seconds);
            if (seconds <= 0) seconds = 20;

            string error = VirtualCameraRegistration.EnsureInstalledForCurrentUser();
            if (error != null)
            {
                Console.WriteLine("REGISTRATION FAILED: " + error);
                return 2;
            }

            TcpListener listener = null;
            VirtualCamEngine engine = null;
            try
            {
                _frames = CreateFrames();
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;

                Thread server = new Thread(delegate() { Serve(listener); });
                server.IsBackground = true;
                server.Start();

                Console.WriteLine("Mock stream: http://127.0.0.1:" + port + "/stream");
                Console.WriteLine("Virtual camera: " + VirtualCameraRegistration.FriendlyName);
                Console.WriteLine("Running for " + seconds + " seconds...");

                engine = new VirtualCamEngine();
                engine.Start(new Uri("http://127.0.0.1:" + port + "/stream"));

                DateTime end = DateTime.UtcNow.AddSeconds(seconds);
                int tick = 0;
                while (DateTime.UtcNow < end)
                {
                    Thread.Sleep(1000);
                    tick++;
                    Console.WriteLine("t=" + tick + "s frames=" + engine.FrameCount +
                        " streaming=" + engine.IsStreaming +
                        " cameraOpen=" + engine.VirtualCameraOpen +
                        " send=" + engine.LastSendResult +
                        " fps=" + engine.Fps);
                }

                Console.WriteLine("Frames received: " + engine.FrameCount);
                Console.WriteLine("Last state: " + engine.StateText);
                Console.WriteLine("Streaming: " + engine.IsStreaming + ", size: " + engine.Width + "x" + engine.Height);
                return engine.FrameCount > 0 ? 0 : 3;
            }
            finally
            {
                _running = false;
                if (engine != null) engine.Dispose();
                if (listener != null) listener.Stop();
                VirtualCameraRegistration.UninstallForCurrentUser();
            }
        }

        private static byte[][] CreateFrames()
        {
            int width = 960;
            int height = 540;
            byte[][] frames = new byte[8][];
            for (int i = 0; i < frames.Length; i++)
            {
                using (Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    // Red top band, blue bottom band and a moving yellow square make
                    // orientation and frame progress easy to see in a capture.
                    graphics.Clear(Color.FromArgb(30, 160, 60));
                    graphics.FillRectangle(Brushes.Red, 0, 0, width, 120);
                    graphics.FillRectangle(Brushes.Blue, 0, height - 120, width, 120);
                    int x = 40 + i * 90;
                    graphics.FillRectangle(Brushes.Yellow, x, 200, 120, 120);
                    using (Font font = new Font("Segoe UI", 36F, FontStyle.Bold))
                    using (StringFormat format = new StringFormat())
                    {
                        format.Alignment = StringAlignment.Center;
                        format.LineAlignment = StringAlignment.Center;
                        graphics.DrawString("LAN WEBCAM TEST " + (i + 1), font, Brushes.White,
                            new RectangleF(120, 190, width - 240, 140), format);
                    }

                    using (MemoryStream buffer = new MemoryStream())
                    {
                        bitmap.Save(buffer, ImageFormat.Jpeg);
                        frames[i] = buffer.ToArray();
                    }
                }
            }
            return frames;
        }

        private static void Serve(TcpListener listener)
        {
            while (_running)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                    client.NoDelay = true;
                    NetworkStream network = client.GetStream();
                    byte[] request = new byte[4096];
                    int total = 0;
                    while (total < request.Length)
                    {
                        int read = network.Read(request, total, request.Length - total);
                        if (read <= 0) break;
                        total += read;
                        string text = Encoding.ASCII.GetString(request, 0, total);
                        if (text.IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                    }

                    string headers =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: multipart/x-mixed-replace; boundary=LanWebcamFrame\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
                    network.Write(headerBytes, 0, headerBytes.Length);
                    network.Flush();

                    int index = 0;
                    while (_running)
                    {
                        byte[] frame = _frames[index % _frames.Length];
                        index++;
                        string partHeader =
                            "--LanWebcamFrame\r\n" +
                            "Content-Type: image/jpeg\r\n" +
                            "Content-Length: " + frame.Length + "\r\n\r\n";
                        byte[] partBytes = Encoding.ASCII.GetBytes(partHeader);
                        network.Write(partBytes, 0, partBytes.Length);
                        network.Write(frame, 0, frame.Length);
                        byte[] crlf = new byte[] { 13, 10 };
                        network.Write(crlf, 0, crlf.Length);
                        network.Flush();
                        Thread.Sleep(66);
                    }
                }
                catch
                {
                    // Client disconnected or the test is stopping.
                }
                finally
                {
                    if (client != null) client.Close();
                }
            }
        }
    }
}
