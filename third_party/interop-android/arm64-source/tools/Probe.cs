using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Common.XrefScans;

static class Probe
{
    static readonly MethodInfo Arm64Scan = typeof(XrefScannerLowLevel).GetMethod("JumpTargetsArm64", BindingFlags.NonPublic | BindingFlags.Static)!;
    static IntPtr[] Scan(IntPtr address, bool ignoreRetn = false, int count = 250) =>
        ((IEnumerable<IntPtr>)Arm64Scan.Invoke(null, new object[] { address, ignoreRetn, count })!).ToArray();
    static void Assert(bool check, string label) { if (!check) throw new Exception(label); Console.WriteLine("PASS " + label); }
    static void Main(string[] args)
    {
        var buffer = Marshal.AllocHGlobal(64);
        try
        {
            uint[] words = { 0x14000004, 0x97FFFFFF, 0x54000040, 0x34000040, 0xD61F0200, 0xD63F0200, 0xD65F03C0, 0x94000002, 0xD65F0000 };
            for (var i=0;i<words.Length;i++) Marshal.WriteInt32(buffer + i*4, unchecked((int)words[i]));
            var targets=Scan(buffer,false,words.Length);
            Assert(targets.SequenceEqual(new[]{buffer+16,buffer}), "B forward, BL negative; skip conditional and BR/BLR; stop RET");
            Assert(Scan(buffer,true,words.Length).SequenceEqual(new[]{buffer+16,buffer,buffer+36}), "ignoreRetn continues to bounded instruction count");
            Assert(Scan(buffer,false,1).Single()==buffer+16, "single-instruction thunk scan");
            Assert(Scan(buffer,false,0).Length==0, "zero instruction budget");
            var maxBranch = Marshal.AllocHGlobal(8);
            try {
                Marshal.WriteInt32(maxBranch,unchecked((int)0x15FFFFFF));
                Marshal.WriteInt32(maxBranch+4,unchecked((int)0x16000000));
                Assert(Scan(maxBranch,false,2).SequenceEqual(new[]{maxBranch+0x7fffffc,maxBranch+4-0x8000000}), "imm26 sign extension at both range boundaries");
            } finally { Marshal.FreeHGlobal(maxBranch); }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        if(args.Length==0) return;
        var image = File.ReadAllBytes(args[0]);
        var module = Marshal.AllocHGlobal(image.Length);
        Marshal.Copy(image,0,module,image.Length);
        try
        {
            // Fixture's executable PT_LOAD has p_offset=p_vaddr=0; no code is executed.
            long Rva(IntPtr p)=>p.ToInt64()-module.ToInt64();
            IntPtr First(string label, IntPtr from){ var targets=Scan(from); Console.WriteLine($"{label} source=0x{Rva(from):x} count={targets.Length} targets={string.Join(",",targets.Select(t=>$"0x{Rva(t):x}"))}"); return targets.First(); }
            IntPtr Last(string label, IntPtr from){ var targets=Scan(from); Console.WriteLine($"{label} source=0x{Rva(from):x} count={targets.Length} targets={string.Join(",",targets.Select(t=>$"0x{Rva(t):x}"))}"); return targets.Last(); }
            var fromType=First("class_from_type",module+0x159b678);
            Assert(Rva(fromType)==0x15c3e10,"fixture class_from_type internal entry");
            var fromName=First("class_from_name",module+0x159b680);
            var nameThunk=Scan(fromName,false,1).SingleOrDefault();
            Console.WriteLine($"Class_FromName final=0x{Rva(nameThunk==IntPtr.Zero?fromName:nameThunk):x}");
            var staticGet=First("field_static_get_value",module+0x159be90);
            var staticInternal=Last("StaticGetValue",staticGet);
            var defaults=Scan(staticInternal);
            Console.WriteLine($"GetFieldDefaultValue candidates={string.Join(",",defaults.Select(t=>$"0x{Rva(t):x}"))} final=0x{Rva(defaults.Length==3?defaults.Last():defaults.First()):x}");
            var virtualMethod=First("object_get_virtual_method",module+0x159c048);
            var generic=Last("Object::GetVirtualMethod",virtualMethod);
            var shimTargets=Scan(generic);
            Console.WriteLine($"Generic shim source=0x{Rva(generic):x} count={shimTargets.Length} targets={string.Join(",",shimTargets.Select(t=>$"0x{Rva(t):x}"))}");
            if(shimTargets.Length==1) shimTargets=Scan(generic,true);
            Console.WriteLine($"Generic considerShim=true final=0x{Rva(shimTargets.Take(2).Last()):x}; considerShim=false final=0x{Rva(generic):x}");
        }
        finally { Marshal.FreeHGlobal(module); }
    }
}
