using System;
using System.Runtime.InteropServices;

namespace WhaleLyrics
{
    public static class AudioPeak
    {
        private static readonly Guid IidAudioMeterInformation =
            new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");

        public static float GetPeak()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            object meterObject = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out device); // eRender, eMultimedia
                if (hr != 0 || device == null) return 0f;

                Guid iid = IidAudioMeterInformation;
                hr = device.Activate(ref iid, 23, IntPtr.Zero, out meterObject); // CLSCTX_ALL
                if (hr != 0 || meterObject == null) return 0f;

                var meter = (IAudioMeterInformation)meterObject;
                float peak;
                hr = meter.GetPeakValue(out peak);
                return hr == 0 ? Math.Max(0f, Math.Min(1f, peak)) : 0f;
            }
            catch
            {
                return 0f;
            }
            finally
            {
                if (meterObject != null && Marshal.IsComObject(meterObject)) Marshal.ReleaseComObject(meterObject);
                if (device != null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
                if (enumerator != null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice(string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection { }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
            [PreserveSig] int GetMeteringChannelCount(out int count);
            [PreserveSig] int GetChannelsPeakValues(int channelCount, [Out] float[] peaks);
            [PreserveSig] int QueryHardwareSupport(out int mask);
        }
    }
}
