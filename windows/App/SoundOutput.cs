using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DesignThrone {
    // WinMM owns each submitted buffer until WHDR_DONE. Limit the queue to
    // three small blocks, so stopping a preview never leaves a long audio tail.
    internal sealed class SoundOutput : IDisposable {
        [StructLayout(LayoutKind.Sequential,Pack=2)] struct Format {
            public ushort tag,channels;public uint rate,bytes;public ushort align,bits,extra;
        }
        [StructLayout(LayoutKind.Sequential)] struct Header {
            public IntPtr data; public uint length,recorded;public UIntPtr user;public uint flags,loops;public IntPtr next,reserved;
        }
        [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr handle,uint id,ref Format fmt,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr h,IntPtr header,uint size);
        [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr h,IntPtr header,uint size);
        [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr h,IntPtr header,uint size);
        [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr h);
        readonly uint size=(uint)Marshal.SizeOf(typeof(Header));
        readonly int flagsOffset=(int)Marshal.OffsetOf(typeof(Header),"flags");
        readonly Queue<IntPtr> queue=new Queue<IntPtr>();
        IntPtr output;
        public bool Available { get{return output!=IntPtr.Zero;} }
        public SoundOutput() {
            if(Environment.OSVersion.Platform!=PlatformID.Win32NT)return;
            var format=new Format{tag=1,channels=2,rate=44100,bytes=176400,align=4,bits=16};
            if(waveOutOpen(out output,UInt32.MaxValue,ref format,IntPtr.Zero,IntPtr.Zero,0)!=0)output=IntPtr.Zero;
        }
        void Release(CancellationToken token) {
            var ptr=queue.Peek();
            while((Marshal.ReadInt32(ptr,flagsOffset)&1)==0){token.ThrowIfCancellationRequested();Thread.Sleep(4);}
            waveOutUnprepareHeader(output,ptr,size);queue.Dequeue();Marshal.FreeHGlobal(ptr);
        }
        public void Write(byte[] data,CancellationToken token) {
            if(!Available)return;
            for(int offset=0;offset<data.Length;offset+=8192) {
                token.ThrowIfCancellationRequested(); if(queue.Count>=3)Release(token);
                int length=Math.Min(8192,data.Length-offset);
                var head=Marshal.AllocHGlobal((int)size+length);
                var payload=IntPtr.Add(head,(int)size);
                Marshal.Copy(data,offset,payload,length);
                Marshal.StructureToPtr(new Header{data=payload,length=(uint)length},head,false);
                if(waveOutPrepareHeader(output,head,size)!=0 || waveOutWrite(output,head,size)!=0){
                    waveOutUnprepareHeader(output,head,size);Marshal.FreeHGlobal(head);throw new InvalidOperationException("Audio output unavailable.");
                }
                queue.Enqueue(head);
            }
        }
        public void Drain(CancellationToken token){while(queue.Count>0)Release(token);}
        public void Dispose(){
            if(!Available)return;
            waveOutReset(output);
            while(queue.Count>0){var p=queue.Dequeue();if(waveOutUnprepareHeader(output,p,size)==0)Marshal.FreeHGlobal(p);}
            waveOutClose(output);output=IntPtr.Zero;
        }
    }
}
