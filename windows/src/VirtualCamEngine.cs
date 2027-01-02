using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;

namespace LanWebcam.VirtualCamera
{
    /// <summary>
    /// Receives MJPEG frames from the phone, converts them and writes them to
    /// the virtual camera. The UI polls the properties below; no callbacks are
    /// raised from the worker thread.
    /// </summary>
    public sealed class VirtualCamEngine : IDisposable
    {
        private readonly object _connectionGate = new object();
        private readonly object _lifecycleGate = new object();
        private readonly object _previewGate = new object();
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(true);
        private readonly UnityCaptureSender _sender = new UnityCaptureSender();

        private Thread _worker;
        private MjpegStream _connection;
        private byte[] _rgba = new byte[0];
        private Bitmap _pendingPreview;
        private long _nextPreviewTicks;
        private long _frameCount;

        private volatile bool _running;
        private volatile bool _disposed;
        private volatile bool _streaming;
        private volatile bool _senderOpen;
        private volatile int _width;
        private volatile int _height;
        private volatile int _fps;
        private volatile string _stateText = "Не подключено";
        private volatile int _stateKind;
        private volatile VirtualCameraSendResult _lastSendResult = VirtualCameraSendResult.NotOpen;

        public bool IsRunning { get { return _running; } }
        public bool IsStreaming { get { return _streaming; } }
        public bool VirtualCameraOpen { get { return _senderOpen; } }
        public int Width { get { return _width; } }
        public int Height { get { return _height; } }
        public int Fps { get { return _fps; } }
        public long FrameCount { get { return Interlocked.Read(ref _frameCount); } }
        public string StateText { get { return _stateText; } }
        public VirtualCameraSendResult LastSendResult { get { return _lastSendResult; } }

        /// <summary>0 = idle, 1 = connecting, 2 = live, 3 = error.</summary>
        public int StateKind { get { return _stateKind; } }

        public void Start(Uri uri)
        {
            if (uri == null) throw new ArgumentNullException("uri");
            lock (_lifecycleGate)
            {
            if (_disposed) throw new ObjectDisposedException("VirtualCamEngine");

            StopInternal();
            _stopEvent.Reset();
            _streaming = false;
            _senderOpen = false;
            _width = 0;
            _height = 0;
            _fps = 0;
            Interlocked.Exchange(ref _frameCount, 0);
            _nextPreviewTicks = 0;
            SetState("Подключение…", 1);
            _running = true;

            lock (_connectionGate)
            {
                _worker = new Thread(delegate() { Run(uri); });
                _worker.IsBackground = true;
                _worker.Name = "LanWebcamReceiver";
                _worker.Start();
            }
            }
        }

        public void Stop()
        {
            lock (_lifecycleGate)
            {
                StopInternal();
            }
        }

        private void StopInternal()
        {
            _running = false;
            _stopEvent.Set();
            CloseConnection();

            Thread worker;
            lock (_connectionGate)
            {
                worker = _worker;
                _worker = null;
            }
            if (worker != null && worker != Thread.CurrentThread)
            {
                try
                {
                    worker.Join(8000);
                }
                catch
                {
                }
            }

            _streaming = false;
            _fps = 0;
            _senderOpen = _sender.IsOpen;
            SetState("Остановлено", 0);
        }

        public Bitmap TakePreview()
        {
            lock (_previewGate)
            {
                Bitmap bitmap = _pendingPreview;
                _pendingPreview = null;
                return bitmap;
            }
        }

        public void Dispose()
        {
            lock (_lifecycleGate)
            {
                if (_disposed) return;
                StopInternal();
                _disposed = true;
                _sender.Dispose();
                lock (_previewGate)
                {
                    if (_pendingPreview != null)
                    {
                        _pendingPreview.Dispose();
                        _pendingPreview = null;
                    }
                }
                _stopEvent.Close();
            }
        }

        private void CloseConnection()
        {
            MjpegStream connection;
            lock (_connectionGate)
            {
                connection = _connection;
                _connection = null;
            }
            if (connection != null)
            {
                try
                {
                    connection.Dispose();
                }
                catch
                {
                }
            }
        }

        private void Run(Uri uri)
        {
            while (_running)
            {
                MjpegStream connection = null;
                try
                {
                    SetState("Подключение…", 1);
                    connection = MjpegStream.Connect(uri, 5000);
                    lock (_connectionGate)
                    {
                        if (!_running)
                        {
                            connection.Dispose();
                            break;
                        }
                        _connection = connection;
                    }

                    long fpsWindowStart = Stopwatch.GetTimestamp();
                    int fpsWindowFrames = 0;
                    bool firstFrame = true;

                    while (_running)
                    {
                        int length = connection.ReadFrame();
                        if (length <= 0) throw new MjpegException("Поток завершён.");

                        int width;
                        int height;
                        using (MemoryStream stream = new MemoryStream(connection.FrameBuffer, 0, length, false))
                        using (Bitmap bitmap = new Bitmap(stream))
                        {
                            width = bitmap.Width;
                            height = bitmap.Height;
                            if (width <= 0 || height <= 0) throw new MjpegException("Пустой кадр.");
                            if ((width & 3) != 0) throw new MjpegException("Ширина кадра должна быть кратна 4.");

                            int needed = checked(width * height * 4);
                            if (_rgba.Length != needed) _rgba = new byte[needed];

                            int outWidth;
                            int outHeight;
                            FrameConverter.ToBottomUpRgba(bitmap, _rgba, out outWidth, out outHeight);

                            if (!_sender.IsOpen) _sender.TryOpen();
                            bool cameraOpen = _sender.IsOpen;
                            if (cameraOpen)
                            {
                                _lastSendResult = _sender.Send(_rgba, outWidth, outHeight);
                            }
                            else
                            {
                                _lastSendResult = VirtualCameraSendResult.NotOpen;
                            }
                            _senderOpen = cameraOpen;
                            _width = outWidth;
                            _height = outHeight;
                            SavePreview(bitmap);
                        }

                        Interlocked.Increment(ref _frameCount);
                        fpsWindowFrames++;
                        long now = Stopwatch.GetTimestamp();
                        long elapsedTicks = now - fpsWindowStart;
                        if (elapsedTicks >= Stopwatch.Frequency)
                        {
                            double seconds = (double)elapsedTicks / Stopwatch.Frequency;
                            _fps = (int)Math.Round(fpsWindowFrames / seconds);
                            fpsWindowFrames = 0;
                            fpsWindowStart = now;
                        }

                        if (firstFrame)
                        {
                            firstFrame = false;
                            _streaming = true;
                            SetState("В эфире", 2);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!_running) break;
                    _streaming = false;
                    _fps = 0;
                    _senderOpen = _sender.IsOpen;
                    SetState(DescribeError(ex), 3);
                    if (_stopEvent.WaitOne(1500)) break;
                }
                finally
                {
                    if (connection != null)
                    {
                        lock (_connectionGate)
                        {
                            if (_connection == connection) _connection = null;
                        }
                        connection.Dispose();
                    }
                }
            }

            _streaming = false;
            if (!_running) _fps = 0;
        }

        private void SavePreview(Bitmap bitmap)
        {
            long now = Stopwatch.GetTimestamp();
            if (_nextPreviewTicks != 0 && now < _nextPreviewTicks) return;
            _nextPreviewTicks = now + Stopwatch.Frequency / 5;

            Bitmap copy;
            try
            {
                copy = new Bitmap(bitmap);
            }
            catch
            {
                return;
            }
            lock (_previewGate)
            {
                if (_pendingPreview != null) _pendingPreview.Dispose();
                _pendingPreview = copy;
            }
        }

        private void SetState(string text, int kind)
        {
            _stateText = text;
            _stateKind = kind;
        }

        private static string DescribeError(Exception ex)
        {
            MjpegException mjpeg = ex as MjpegException;
            if (mjpeg != null) return mjpeg.Message;
            if (ex is System.Net.Sockets.SocketException)
            {
                return "Нет связи с телефоном. Проверьте адрес, Wi-Fi и трансляцию.";
            }
            if (ex is IOException)
            {
                return "Поток прерван. Проверьте адрес и Wi-Fi.";
            }
            if (ex is ArgumentException)
            {
                return "Поток вернул повреждённый кадр.";
            }
            if (ex is OutOfMemoryException)
            {
                return "Недостаточно памяти для кадра.";
            }
            if (ex is System.Runtime.InteropServices.ExternalException)
            {
                return "Не удалось декодировать кадр JPEG.";
            }
            return "Ошибка: " + ex.Message;
        }
    }
}
