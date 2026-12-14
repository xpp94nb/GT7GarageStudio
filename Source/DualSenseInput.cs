using System;
using System.Runtime.InteropServices;

namespace GT7GarageStudio
{
    // A form receives only gamepad reports. No exclusive open, output reports,
    // device mode changes or synthetic input. All callbacks run on its UI thread.
    internal sealed class DualSenseInput
    {
        internal const int DeviceChange=0x00FE, InputMessage=0x00FF;
        private const uint InputSink=0x100, Notify=0x2000;
        private const uint GetInput=0x10000003, DeviceInfo=0x2000000B;
        private static readonly int Header=8+2*IntPtr.Size;
        private readonly byte[] packet=new byte[8192];
        private IntPtr known, ignored, active;
        private bool listening;
        private double lastReport;
        private ControllerInput current;

        [StructLayout(LayoutKind.Sequential)]
        private struct Registration {
            public ushort Page,Usage;
            public uint Flags;
            public IntPtr Window;
        }
        [StructLayout(LayoutKind.Sequential,Size=32)]
        private struct Device {
            public uint Size,Kind,Vendor,Product,Version;
            public ushort Page,Usage;
        }
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern bool RegisterRawInputDevices(ref Registration device,uint count,uint size);
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern uint GetRawInputData(IntPtr input,uint command,[Out] byte[] data,ref uint bytes,uint header);
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern uint GetRawInputDeviceInfoW(IntPtr device,uint command,ref Device data,ref uint size);

        internal bool Start(IntPtr window)
        {
            listening=false; known=ignored=active=IntPtr.Zero; current=new ControllerInput();
            if(window==IntPtr.Zero) return false;
            try {
                var registration=new Registration { Page=1,Usage=5,Flags=InputSink|Notify,Window=window };
                listening=RegisterRawInputDevices(ref registration,1,(uint)Marshal.SizeOf(typeof(Registration)));
            } catch(ExternalException) { }
            return listening;
        }
        private bool Accept(IntPtr handle)
        {
            if(handle==IntPtr.Zero || handle==ignored) return false;
            if(handle==known) return true;
            uint size=(uint)Marshal.SizeOf(typeof(Device));
            Device device=new Device { Size=size };
            if(GetRawInputDeviceInfoW(handle,DeviceInfo,ref device,ref size)==UInt32.MaxValue) return false;
            if(device.Kind==2 && device.Page==1 && device.Usage==5 &&
                device.Vendor==0x054c && (device.Product==0x0ce6 || device.Product==0x0df2)) {
                known=handle;
                return true;
            }
            ignored=handle;return false;
        }
        internal void OnMessage(int message,IntPtr parameter,IntPtr data,double now)
        {
            if(!listening) return;
            if(message==DeviceChange) {
                if(known==data) known=IntPtr.Zero;
                if(ignored==data) ignored=IntPtr.Zero;
                if(parameter.ToInt64()==2) Removed(data);
                return;
            }
            if(message!=InputMessage) return;
            uint bytes=(uint)packet.Length;
            uint read=GetRawInputData(data,GetInput,packet,ref bytes,(uint)Header);
            if(read>packet.Length || read<Header+8 || BitConverter.ToUInt32(packet,0)!=2) return;
            IntPtr handle=IntPtr.Size==8 ? new IntPtr(BitConverter.ToInt64(packet,8)) : new IntPtr(BitConverter.ToInt32(packet,8));
            if(!Accept(handle)) return;
            int length=BitConverter.ToInt32(packet,Header), count=BitConverter.ToInt32(packet,Header+4);
            if(length<=0 || count<=0 || count>((int)read-Header-8)/length) return;
            // Windows may deliver several reports at once. Keep the freshest.
            Receive(handle,packet,Header+8+(count-1)*length,length,now);
        }
        internal void Receive(IntPtr handle,byte[] report,int start,int length,double now)
        {
            if(handle==IntPtr.Zero || (handle!=active && Read(now).Connected)) return;
            ControllerInput value;
            if(!Decode(report,start,length,out value)) return;
            active=handle;current=value;lastReport=now;
        }
        internal void Removed(IntPtr handle)
        {
            if(active==handle) { current=new ControllerInput();active=IntPtr.Zero; }
        }
        internal ControllerInput Read(double now)
        {
            // Stale motion must stop even if a removal notification was lost.
            return now-lastReport<=.25 && now>=lastReport ? current : new ControllerInput();
        }
        internal static bool Decode(byte[] report,int start,int length,out ControllerInput input)
        {
            input=new ControllerInput();
            if(report==null || start<0 || length<=0 || start>report.Length-length) return false;
            // USB report 01, Bluetooth standard 01 (possibly padded), or
            // Bluetooth enhanced 31 with an extra sequence byte.
            byte id=report[start];
            bool basic=id==1 && (length==10 || length==78);
            if(!basic && !(id==1 && length==64) && !(id==0x31 && length==78)) return false;
            int sticks=start+(id==0x31 ? 2 : 1);
            int trigger=sticks+(basic ? 7 : 4);
            int shoulder=sticks+(basic ? 5 : 8);
            input=ControllerInput.FromRaw((ushort)((report[shoulder]&3)<<8),
                report[trigger],report[trigger+1],
                Axis(report[sticks]),Axis(255-report[sticks+1]),
                Axis(report[sticks+2]),Axis(255-report[sticks+3]));
            input.IsDualSense=true;
            return true;
        }
        private static short Axis(int value)
        {
            // An eight-bit stick can settle on either side of its midpoint.
            // Keep the other axis at zero even during a full one-axis pan.
            return (short)(value<=127 ? (value-127)*32768/127 : (value-128)*32767/127);
        }
    }
}
