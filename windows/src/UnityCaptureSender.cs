using System;

namespace LanWebcam.VirtualCamera
{
    public enum VirtualCameraSendResult
    {
        NotOpen,
        Busy,
        TooLarge,
        InvalidFrame,
        FrameSkipped,
        Success
    }

    /// <summary>
    /// Sends RGBA8 frames to the UnityCapture DirectShow filter through its
    /// shared-memory protocol. The filter creates the synchronisation objects
    /// when a camera application opens the virtual camera.
    /// </summary>
    public sealed class UnityCaptureSender : IDisposable
    {
        private const string MutexName = "UnityCapture_Mutx";
        private const string WantEventName = "UnityCapture_Want";
        private const string SentEventName = "UnityCapture_Sent";
        private const string DataMappingName = "UnityCapture_Data";

        private const int HeaderSize = 32;
        private const int OffsetWidth = 4;
        private const int OffsetHeight = 8;
        private const int OffsetStride = 12;
        private const int OffsetFormat = 16;
        private const int OffsetResize = 20;
        private const int OffsetMirror = 24;
        private const int OffsetTimeout = 28;
        private const int FormatUint8 = 0;
        private const uint MaxImageSize = 3840u * 2160u * 4u * 2u;

        private readonly object _sync = new object();
        private IntPtr _mutex = IntPtr.Zero;
        private IntPtr _wantEvent = IntPtr.Zero;
        private IntPtr _sentEvent = IntPtr.Zero;
        private IntPtr _mapping = IntPtr.Zero;
        private IntPtr _view = IntPtr.Zero;
        private bool _disposed;
        private volatile bool _isOpen;

        public bool IsOpen
        {
            get { return _isOpen; }
        }

        /// <summary>
        /// Tries to connect to an open virtual camera instance. It is safe to
        /// call repeatedly until a capture application opens the camera.
        /// </summary>
        public bool TryOpen()
        {
            lock (_sync)
            {
                if (_disposed) return false;
                if (_view != IntPtr.Zero)
                {
                    _isOpen = true;
                    return true;
                }

                // The DirectShow filter creates the mutex first. The sender then
                // creates the "want" event; the filter creates "sent" and the
                // shared mapping on its next receive attempt.
                if (_mutex == IntPtr.Zero)
                {
                    IntPtr mutex = NativeMethods.OpenMutex(
                        NativeMethods.Synchronize | NativeMethods.MutexModifyState,
                        false,
                        MutexName);
                    if (NativeMethods.IsInvalidHandle(mutex)) return false;
                    _mutex = mutex;
                }

                if (_wantEvent == IntPtr.Zero)
                {
                    IntPtr want = NativeMethods.CreateEvent(IntPtr.Zero, false, false, WantEventName);
                    if (NativeMethods.IsInvalidHandle(want))
                    {
                        CloseHandles();
                        return false;
                    }
                    _wantEvent = want;
                }

                if (_sentEvent == IntPtr.Zero)
                {
                    IntPtr sent = NativeMethods.OpenEvent(
                        NativeMethods.EventModifyState,
                        false,
                        SentEventName);
                    if (NativeMethods.IsInvalidHandle(sent)) return false;
                    _sentEvent = sent;
                }

                if (_mapping == IntPtr.Zero)
                {
                    IntPtr mapping = NativeMethods.OpenFileMapping(
                        NativeMethods.FileMapWrite,
                        false,
                        DataMappingName);
                    if (NativeMethods.IsInvalidHandle(mapping)) return false;
                    _mapping = mapping;
                }

                IntPtr view = NativeMethods.MapViewOfFile(
                    _mapping,
                    NativeMethods.FileMapWrite,
                    0,
                    0,
                    UIntPtr.Zero);
                if (view == IntPtr.Zero)
                {
                    NativeMethods.CloseHandle(_mapping);
                    _mapping = IntPtr.Zero;
                    return false;
                }

                _view = view;
                _isOpen = true;
                return true;
            }
        }

        /// <summary>
        /// Copies one top-down image into the shared buffer. UnityCapture
        /// expects bottom-up RGBA8 bytes; the caller must prepare that order.
        /// </summary>
        public VirtualCameraSendResult Send(byte[] rgbaPixels, int width, int height)
        {
            lock (_sync)
            {
                if (_disposed || _view == IntPtr.Zero) return VirtualCameraSendResult.NotOpen;
                if (rgbaPixels == null || width <= 0 || height <= 0) return VirtualCameraSendResult.InvalidFrame;

                long expectedLong = (long)width * (long)height * 4L;
                if (expectedLong > int.MaxValue || rgbaPixels.Length != (int)expectedLong)
                {
                    return VirtualCameraSendResult.InvalidFrame;
                }
                int expected = (int)expectedLong;
                if ((uint)expected > MaxImageSize) return VirtualCameraSendResult.TooLarge;

                uint wait = NativeMethods.WaitForSingleObject(_mutex, 250);
                if (wait != NativeMethods.WaitObject0 && wait != NativeMethods.WaitAbandoned)
                {
                    return VirtualCameraSendResult.Busy;
                }

                try
                {
                    uint maxSize = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(_view, 0));
                    if (maxSize < (uint)expected) return VirtualCameraSendResult.TooLarge;

                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetWidth, width);
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetHeight, height);
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetStride, width);
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetFormat, FormatUint8);
                    // 1 = linear resize: the filter fits the frame into the output
                    // size requested by the consuming app (with letterboxing).
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetResize, 1);
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetMirror, 0);
                    System.Runtime.InteropServices.Marshal.WriteInt32(_view, OffsetTimeout, 1000);
                    IntPtr data = new IntPtr(_view.ToInt64() + HeaderSize);
                    System.Runtime.InteropServices.Marshal.Copy(rgbaPixels, 0, data, expected);
                }
                finally
                {
                    NativeMethods.ReleaseMutex(_mutex);
                }

                NativeMethods.SetEvent(_sentEvent);
                uint want = NativeMethods.WaitForSingleObject(_wantEvent, 0);
                return want == NativeMethods.WaitObject0
                    ? VirtualCameraSendResult.Success
                    : VirtualCameraSendResult.FrameSkipped;
            }
        }

        private void CloseHandles()
        {
            _isOpen = false;
            if (_view != IntPtr.Zero)
            {
                NativeMethods.UnmapViewOfFile(_view);
                _view = IntPtr.Zero;
            }
            if (_mapping != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_mapping);
                _mapping = IntPtr.Zero;
            }
            if (_sentEvent != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_sentEvent);
                _sentEvent = IntPtr.Zero;
            }
            if (_wantEvent != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_wantEvent);
                _wantEvent = IntPtr.Zero;
            }
            if (_mutex != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_mutex);
                _mutex = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                CloseHandles();
            }
        }
    }
}
