using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace LanWebcam.VirtualCamera
{
    /// <summary>
    /// Registers the 64-bit UnityCapture DirectShow filter under the current
    /// Windows user (HKCU), so no administrator rights are needed. The same
    /// registry layout is used by other apps that bundle UnityCapture.
    /// </summary>
    public static class VirtualCameraRegistration
    {
        public const string FriendlyName = "LAN Webcam Virtual Camera";
        public const string FilterClsid64 = "{5C2CD55C-92AD-4999-8666-912BD3E70010}";
        public const string VideoInputDeviceCategory = "{860BB310-5D01-11D0-BD3B-00A0C911CE86}";

        private const string ClassesPath = "SOFTWARE\\Classes";
        private static readonly Guid SystemDeviceEnumClass = new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");

        public static string FilterDllPath
        {
            get
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UnityCaptureFilter64.dll");
            }
        }

        /// <summary>Returns null on success, otherwise a user-readable error.</summary>
        public static string EnsureInstalledForCurrentUser()
        {
            string dllPath = FilterDllPath;
            if (!File.Exists(dllPath))
            {
                return "Не найден файл виртуальной камеры: " + dllPath;
            }

            try
            {
                string fullDllPath = Path.GetFullPath(dllPath);
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey classes = baseKey.CreateSubKey(ClassesPath))
                {
                    if (classes == null)
                    {
                        return "Не удалось открыть раздел реестра пользователя.";
                    }

                    using (RegistryKey classKey = classes.CreateSubKey("CLSID\\" + FilterClsid64))
                    {
                        if (classKey != null)
                        {
                            classKey.SetValue(null, FriendlyName, RegistryValueKind.String);
                        }
                    }

                    using (RegistryKey inprocKey = classes.CreateSubKey("CLSID\\" + FilterClsid64 + "\\InprocServer32"))
                    {
                        if (inprocKey != null)
                        {
                            inprocKey.SetValue(null, fullDllPath, RegistryValueKind.String);
                            inprocKey.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
                        }
                    }

                    using (RegistryKey sourceInstance = classes.CreateSubKey(
                        "CLSID\\" + FilterClsid64 + "\\Instance\\" + FilterClsid64))
                    {
                        if (sourceInstance != null)
                        {
                            // Teams, Skype and some other apps expect a DevicePath value.
                            sourceInstance.SetValue("DevicePath", "foo:bar", RegistryValueKind.String);
                        }
                    }

                    using (RegistryKey categoryInstance = classes.CreateSubKey(
                        "CLSID\\" + VideoInputDeviceCategory + "\\Instance\\" + FilterClsid64))
                    {
                        if (categoryInstance != null)
                        {
                            categoryInstance.SetValue("CLSID", FilterClsid64, RegistryValueKind.String);
                            categoryInstance.SetValue("FriendlyName", FriendlyName, RegistryValueKind.String);
                        }
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                return "Не удалось зарегистрировать виртуальную камеру: " + ex.Message;
            }
        }

        /// <summary>Returns null on success, otherwise a user-readable error.</summary>
        public static string UninstallForCurrentUser()
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey classes = baseKey.OpenSubKey(ClassesPath, true))
                {
                    if (classes == null) return null;
                    classes.DeleteSubKeyTree("CLSID\\" + FilterClsid64, false);
                    classes.DeleteSubKeyTree(
                        "CLSID\\" + VideoInputDeviceCategory + "\\Instance\\" + FilterClsid64,
                        false);
                }
                return null;
            }
            catch (Exception ex)
            {
                return "Не удалось удалить регистрацию камеры: " + ex.Message;
            }
        }

        public static bool IsRegisteredForThisCopy()
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey inproc = baseKey.OpenSubKey(ClassesPath + "\\CLSID\\" + FilterClsid64 + "\\InprocServer32"))
                using (RegistryKey category = baseKey.OpenSubKey(
                    ClassesPath + "\\CLSID\\" + VideoInputDeviceCategory + "\\Instance\\" + FilterClsid64))
                {
                    if (inproc == null || category == null) return false;
                    string registeredPath = inproc.GetValue(null) as string;
                    string registeredName = category.GetValue("FriendlyName") as string;
                    if (string.IsNullOrEmpty(registeredPath) || !File.Exists(registeredPath)) return false;
                    if (string.IsNullOrEmpty(registeredName) || registeredName != FriendlyName) return false;
                    return string.Equals(
                        Path.GetFullPath(registeredPath),
                        Path.GetFullPath(FilterDllPath),
                        StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Names of cameras visible through the Windows DirectShow device enumerator.</summary>
        public static List<string> EnumerateVideoDeviceNames()
        {
            List<string> names = new List<string>();
            object enumeratorObject = null;
            IEnumMoniker enumMoniker = null;
            try
            {
                Type enumeratorType = Type.GetTypeFromCLSID(SystemDeviceEnumClass);
                if (enumeratorType == null) return names;
                enumeratorObject = Activator.CreateInstance(enumeratorType);
                ICreateDevEnum deviceEnumerator = (ICreateDevEnum)enumeratorObject;
                Guid category = new Guid(VideoInputDeviceCategory);
                int hr = deviceEnumerator.CreateClassEnumerator(ref category, out enumMoniker, 0);
                if (hr != 0 || enumMoniker == null) return names;

                IMoniker[] monikers = new IMoniker[1];
                while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
                {
                    IMoniker moniker = monikers[0];
                    try
                    {
                        string friendlyName = null;
                        string displayName = null;
                        try
                        {
                            Guid bagIid = typeof(IPropertyBag).GUID;
                            object bagObject;
                            moniker.BindToObject(null, null, ref bagIid, out bagObject);
                            try
                            {
                                IPropertyBag bag = (IPropertyBag)bagObject;
                                object value;
                                if (bag.Read("FriendlyName", out value, IntPtr.Zero) == 0)
                                {
                                    friendlyName = value as string;
                                }
                            }
                            finally
                            {
                                if (bagObject != null && Marshal.IsComObject(bagObject))
                                {
                                    Marshal.ReleaseComObject(bagObject);
                                }
                            }
                        }
                        catch
                        {
                            // Some filters do not support IPropertyBag.
                        }

                        try
                        {
                            moniker.GetDisplayName(null, null, out displayName);
                        }
                        catch
                        {
                            // Some monikers have no display name.
                        }

                        string name = !string.IsNullOrEmpty(friendlyName) ? friendlyName : displayName;
                        if (!string.IsNullOrEmpty(name)) names.Add(name);
                    }
                    finally
                    {
                        if (moniker != null && Marshal.IsComObject(moniker))
                        {
                            Marshal.ReleaseComObject(moniker);
                        }
                    }
                }
            }
            catch
            {
                // The caller treats an empty list as "not confirmed".
            }
            finally
            {
                if (enumMoniker != null && Marshal.IsComObject(enumMoniker))
                {
                    Marshal.ReleaseComObject(enumMoniker);
                }
                if (enumeratorObject != null && Marshal.IsComObject(enumeratorObject))
                {
                    Marshal.ReleaseComObject(enumeratorObject);
                }
            }
            return names;
        }

        [ComImport]
        [Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator(
                [In] ref Guid category,
                [MarshalAs(UnmanagedType.Interface)] out IEnumMoniker enumMoniker,
                [In] int flags);
        }

        [ComImport]
        [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig]
            int Read(
                [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
                [MarshalAs(UnmanagedType.Struct)] out object value,
                [In] IntPtr errorLog);

            [PreserveSig]
            int Write(
                [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
                [MarshalAs(UnmanagedType.Struct)] ref object value);
        }
    }
}
