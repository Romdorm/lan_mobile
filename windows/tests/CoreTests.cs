using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using LanWebcam.VirtualCamera;

namespace LanWebcam.Tests
{
    internal static class CoreTests
    {
        private static int _failures;

        private static int Main()
        {
            Run("StreamAddress.Normalize", TestAddressNormalize);
            Run("FrameConverter.ToBottomUpRgba", TestFrameConverter);
            Run("FrameConverter JPEG decode", TestJpegDecode);
            Run("MjpegStream multipart parsing", TestMjpegStream);
            Run("UnityCapture shared memory handshake", TestUnityCaptureHandshake);
            Run("Virtual camera registration and enumeration", TestRegistration);

            Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : "TESTS FAILED: " + _failures);
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("PASS: " + name);
            }
            catch (Exception ex)
            {
                _failures++;
                Console.WriteLine("FAIL: " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void AssertEqual(object expected, object actual)
        {
            if (!object.Equals(expected, actual))
            {
                throw new Exception("expected " + expected + ", got " + actual);
            }
        }

        private static void TestAddressNormalize()
        {
            AssertEqual("http://192.168.1.5:8080/stream", StreamAddress.Normalize("192.168.1.5:8080").ToString());
            AssertEqual("http://192.168.1.5:8080/stream", StreamAddress.Normalize("http://192.168.1.5:8080").ToString());
            AssertEqual("http://192.168.1.5:8080/stream", StreamAddress.Normalize("http://192.168.1.5:8080/").ToString());
            AssertEqual("http://192.168.1.5:8080/stream", StreamAddress.Normalize("http://192.168.1.5:8080/embed").ToString());
            AssertEqual("http://192.168.1.5:8080/stream", StreamAddress.Normalize("http://192.168.1.5:8080/index.html").ToString());
            AssertEqual("http://192.168.1.5:8080/stream?x=1", StreamAddress.Normalize("http://192.168.1.5:8080/stream?x=1").ToString());
            AssertThrowsAddress("");
            AssertThrowsAddress("https://192.168.1.5:8080");
        }

        private static void AssertThrowsAddress(string input)
        {
            bool thrown = false;
            try
            {
                StreamAddress.Normalize(input);
            }
            catch (ArgumentException)
            {
                thrown = true;
            }
            Assert(thrown, "address should be rejected: " + input);
        }

        private static void TestFrameConverter()
        {
            using (Bitmap bitmap = new Bitmap(4, 2, PixelFormat.Format32bppArgb))
            {
                bitmap.SetPixel(0, 0, Color.FromArgb(255, 10, 20, 30));
                bitmap.SetPixel(0, 1, Color.FromArgb(255, 1, 2, 3));
                bitmap.SetPixel(3, 1, Color.FromArgb(255, 200, 100, 50));

                byte[] rgba = new byte[4 * 2 * 4];
                int width;
                int height;
                FrameConverter.ToBottomUpRgba(bitmap, rgba, out width, out height);

                AssertEqual(4, width);
                AssertEqual(2, height);
                // Output row 0 is the bottom source row.
                AssertEqual((byte)1, rgba[0]);
                AssertEqual((byte)2, rgba[1]);
                AssertEqual((byte)3, rgba[2]);
                AssertEqual((byte)255, rgba[3]);
                // Top-left source pixel ends up in the last output row.
                int topLeft = (1 * 4 + 0) * 4;
                AssertEqual((byte)10, rgba[topLeft]);
                AssertEqual((byte)20, rgba[topLeft + 1]);
                AssertEqual((byte)30, rgba[topLeft + 2]);
                AssertEqual((byte)255, rgba[topLeft + 3]);
                // Bottom-right source pixel is at the end of output row 0.
                int bottomRight = 3 * 4;
                AssertEqual((byte)200, rgba[bottomRight]);
                AssertEqual((byte)100, rgba[bottomRight + 1]);
                AssertEqual((byte)50, rgba[bottomRight + 2]);
            }
        }

        private static void TestJpegDecode()
        {
            byte[] jpeg;
            using (Bitmap source = new Bitmap(64, 32, PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(source))
            {
                graphics.FillRectangle(Brushes.Red, 0, 0, 32, 32);
                graphics.FillRectangle(Brushes.Blue, 32, 0, 32, 32);
                using (MemoryStream encoded = new MemoryStream())
                {
                    source.Save(encoded, ImageFormat.Jpeg);
                    jpeg = encoded.ToArray();
                }
            }

            using (MemoryStream stream = new MemoryStream(jpeg, false))
            using (Bitmap decoded = new Bitmap(stream))
            {
                byte[] rgba = new byte[decoded.Width * decoded.Height * 4];
                int width;
                int height;
                FrameConverter.ToBottomUpRgba(decoded, rgba, out width, out height);
                AssertEqual(64, width);
                AssertEqual(32, height);

                // Top-left of the image is red and must be in the last output row.
                int topLeft = ((height - 1) * width + 8) * 4;
                Assert(rgba[topLeft] > 150 && rgba[topLeft + 1] < 100 && rgba[topLeft + 2] < 100,
                    "top-left should be red");
                // Top-right is blue, also in the last output row.
                int topRight = ((height - 1) * width + 56) * 4;
                Assert(rgba[topRight] < 100 && rgba[topRight + 1] < 100 && rgba[topRight + 2] > 150,
                    "top-right should be blue");
                // Output row 0 is the bottom row and is still red on the left.
                int bottomLeft = 8 * 4;
                Assert(rgba[bottomLeft] > 150 && rgba[bottomLeft + 2] < 100,
                    "bottom-left should be red");
                AssertEqual((byte)255, rgba[topLeft + 3]);
            }
        }

        private static void TestMjpegStream()
        {
            byte[] frame1 = new byte[] { 0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9 };
            byte[] frame2 = new byte[] { 0xFF, 0xD8, 9, 8, 7, 6, 5, 0xFF, 0xD9 };

            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Exception serverError = null;

            Thread serverThread = new Thread(delegate()
            {
                try
                {
                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        NetworkStream network = client.GetStream();
                        byte[] request = new byte[4096];
                        int total = 0;
                        string requestText = "";
                        while (total < request.Length)
                        {
                            int read = network.Read(request, total, request.Length - total);
                            if (read <= 0) break;
                            total += read;
                            requestText = Encoding.ASCII.GetString(request, 0, total);
                            if (requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                        }
                        Assert(requestText.StartsWith("GET /stream HTTP/1.1", StringComparison.Ordinal), "bad request line");

                        string headers =
                            "HTTP/1.1 200 OK\r\n" +
                            "Content-Type: multipart/x-mixed-replace; boundary=\"TestBoundary\"\r\n" +
                            "Connection: close\r\n\r\n";
                        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
                        network.Write(headerBytes, 0, headerBytes.Length);
                        WritePart(network, "TestBoundary", frame1);
                        WritePart(network, "TestBoundary", frame2);
                        network.Flush();
                    }
                }
                catch (Exception ex)
                {
                    serverError = ex;
                }
            });
            serverThread.IsBackground = true;
            serverThread.Start();

            try
            {
                using (MjpegStream stream = MjpegStream.Connect(new Uri("http://127.0.0.1:" + port + "/stream"), 3000))
                {
                    int length1 = stream.ReadFrame();
                    AssertEqual(frame1.Length, length1);
                    AssertBytes(frame1, stream.FrameBuffer, length1);

                    int length2 = stream.ReadFrame();
                    AssertEqual(frame2.Length, length2);
                    AssertBytes(frame2, stream.FrameBuffer, length2);

                    bool ended = false;
                    try
                    {
                        stream.ReadFrame();
                    }
                    catch (MjpegException)
                    {
                        ended = true;
                    }
                    Assert(ended, "third ReadFrame should report end of stream");
                }
                serverThread.Join(3000);
                if (serverError != null) throw new Exception("mock server: " + serverError.Message);
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void WritePart(NetworkStream network, string boundary, byte[] data)
        {
            string headers =
                "--" + boundary + "\r\n" +
                "Content-Type: image/jpeg\r\n" +
                "Content-Length: " + data.Length + "\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            network.Write(headerBytes, 0, headerBytes.Length);
            network.Write(data, 0, data.Length);
            byte[] crlf = new byte[] { 13, 10 };
            network.Write(crlf, 0, crlf.Length);
        }

        private static void AssertBytes(byte[] expected, byte[] actual, int count)
        {
            AssertEqual(expected.Length, count);
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    throw new Exception("byte mismatch at " + i + ": expected " + expected[i] + ", got " + actual[i]);
                }
            }
        }

        private static void TestUnityCaptureHandshake()
        {
            Mutex mutex = null;
            EventWaitHandle sentEvent = null;
            EventWaitHandle wantEvent = null;
            MemoryMappedFile mapping = null;
            MemoryMappedViewAccessor accessor = null;
            UnityCaptureSender sender = new UnityCaptureSender();
            try
            {
                mutex = new Mutex(false, "UnityCapture_Mutx");
                bool first = sender.TryOpen();
                Assert(!first, "sender must wait until the filter creates Sent and Data");

                sentEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "UnityCapture_Sent");
                mapping = MemoryMappedFile.CreateNew("UnityCapture_Data", 32 + 16);
                accessor = mapping.CreateViewAccessor(0, 32 + 16);
                accessor.Write(0, 16); // maxSize

                bool second = sender.TryOpen();
                Assert(second, "second TryOpen should connect");

                wantEvent = EventWaitHandle.OpenExisting("UnityCapture_Want");
                wantEvent.Set();

                byte[] rgba = new byte[]
                {
                    1, 2, 3, 255,
                    4, 5, 6, 255,
                    7, 8, 9, 255,
                    10, 11, 12, 255
                };
                VirtualCameraSendResult result = sender.Send(rgba, 2, 2);
                AssertEqual(VirtualCameraSendResult.Success, result);

                AssertEqual(2, accessor.ReadInt32(4));
                AssertEqual(2, accessor.ReadInt32(8));
                AssertEqual(2, accessor.ReadInt32(12));
                AssertEqual(0, accessor.ReadInt32(16));
                AssertEqual(1, accessor.ReadInt32(20));
                AssertEqual(0, accessor.ReadInt32(24));
                AssertEqual(1000, accessor.ReadInt32(28));

                byte[] read = new byte[16];
                accessor.ReadArray(32, read, 0, read.Length);
                AssertBytes(rgba, read, rgba.Length);
                Assert(sentEvent.WaitOne(0), "Sent event should be signaled");
            }
            finally
            {
                if (wantEvent != null) wantEvent.Dispose();
                sender.Dispose();
                if (accessor != null) accessor.Dispose();
                if (mapping != null) mapping.Dispose();
                if (sentEvent != null) sentEvent.Dispose();
                if (mutex != null) mutex.Dispose();
            }
        }

        private static void TestRegistration()
        {
            string error = VirtualCameraRegistration.EnsureInstalledForCurrentUser();
            try
            {
                if (error != null) throw new Exception(error);
                Assert(VirtualCameraRegistration.IsRegisteredForThisCopy(), "registration should match this copy");

                List<string> names = VirtualCameraRegistration.EnumerateVideoDeviceNames();
                Console.WriteLine("  Cameras seen by Windows: " + string.Join(", ", names.ToArray()));
                bool found = names.Contains(VirtualCameraRegistration.FriendlyName);
                if (!found)
                {
                    // DirectShow may expose the software device under its moniker id;
                    // apps resolve the friendly name from the same category entry.
                    for (int i = 0; i < names.Count; i++)
                    {
                        if (names[i].IndexOf(VirtualCameraRegistration.FilterClsid64,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            found = true;
                            break;
                        }
                    }
                }
                Assert(found, "virtual camera was not enumerated by DirectShow; registry may need refresh");
            }
            finally
            {
                VirtualCameraRegistration.UninstallForCurrentUser();
            }
            Assert(!VirtualCameraRegistration.IsRegisteredForThisCopy(), "registration should be removed");
        }
    }
}
