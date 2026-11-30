using Iced.Intel;
using System.Runtime.InteropServices;

namespace Il2CppInterop.Common.XrefScans;

public static class XrefScannerLowLevel
{
    /// <summary>Enumerates direct AArch64 B/BL targets or the original Iced x86 flow.
    /// The ARM64 path intentionally resolves only PC-relative direct branches; register
    /// indirect BR/BLR targets require runtime register state and are skipped.
    /// </summary>
    public static IEnumerable<IntPtr> JumpTargets(IntPtr codeStart, bool ignoreRetn = false)
        => JumpTargets(codeStart, ignoreRetn, 250);

    public static IEnumerable<IntPtr> JumpTargets(IntPtr codeStart, bool ignoreRetn, int instructions)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return JumpTargetsArm64(codeStart, ignoreRetn, instructions);

        return JumpTargetsImpl(XrefScanner.DecoderForAddress(codeStart), ignoreRetn);
    }

    private static IEnumerable<IntPtr> JumpTargetsImpl(Decoder myDecoder, bool ignoreRetn)
    {
        var firstFlowControl = true;

        while (true)
        {
            myDecoder.Decode(out var instruction);
            if (myDecoder.LastError == DecoderError.NoMoreBytes) yield break;

            // 0xcc - padding after most functions
            if (instruction.Mnemonic == Mnemonic.Int3)
                yield break;

            if (instruction.FlowControl == FlowControl.Return && !ignoreRetn)
                yield break;

            if (instruction.FlowControl == FlowControl.UnconditionalBranch ||
                instruction.FlowControl == FlowControl.Call)
            {
                // We hope and pray that the compiler didn't use short jumps for any function calls
                if (!instruction.IsJmpShort)
                {
                    yield return (IntPtr)ExtractTargetAddress(in instruction);
                    if (firstFlowControl && instruction.FlowControl == FlowControl.UnconditionalBranch) yield break;
                }
            }

            if (instruction.FlowControl != FlowControl.Next)
            {
                firstFlowControl = false;
            }
        }
    }

    public static IEnumerable<IntPtr> CallAndIndirectTargets(IntPtr pointer)
    {
        return CallAndIndirectTargetsImpl(XrefScanner.DecoderForAddress(pointer, 1024 * 1024));
    }

    private static IEnumerable<IntPtr> CallAndIndirectTargetsImpl(Decoder decoder)
    {
        while (true)
        {
            decoder.Decode(out var instruction);
            if (decoder.LastError == DecoderError.NoMoreBytes) yield break;

            if (instruction.FlowControl == FlowControl.Return)
                yield break;

            if (instruction.Mnemonic == Mnemonic.Int || instruction.Mnemonic == Mnemonic.Int1)
                yield break;

            if (instruction.Mnemonic == Mnemonic.Call || instruction.Mnemonic == Mnemonic.Jmp)
            {
                var targetAddress = XrefScanner.ExtractTargetAddress(instruction);
                if (targetAddress != 0)
                    yield return (IntPtr)targetAddress;
                continue;
            }

            if (instruction.Mnemonic == Mnemonic.Lea)
                if (instruction.MemoryBase == Register.RIP)
                {
                    var targetAddress = instruction.IPRelativeMemoryAddress;
                    if (targetAddress != 0)
                        yield return (IntPtr)targetAddress;
                }
        }
    }

    // Instruction-order enumeration matches the original ARM64 IL: do not follow
    // B into its destination and do not stop at B. First()/Last() are chosen by
    // each Runtime locator, while RET and the instruction budget bound this scan.
    private static IEnumerable<IntPtr> JumpTargetsArm64(IntPtr codeStart, bool ignoreRetn, int instructions)
    {
        if (codeStart == IntPtr.Zero) throw new NullReferenceException(nameof(codeStart));
        if (instructions < 0 || instructions > int.MaxValue / 4)
            throw new ArgumentOutOfRangeException(nameof(instructions));

        for (var index = 0; index < instructions; index++)
        {
            var address = codeStart + index * 4;
            uint word = unchecked((uint)Marshal.ReadInt32(address));
            if (IsRet(word) && !ignoreRetn) yield break;
            if (TryDecodeBranch(word, address, out var target, out _))
                yield return target;
        }
    }

    private static bool TryDecodeBranch(uint word, IntPtr address, out IntPtr target, out bool unconditional)
    {
        target = IntPtr.Zero;
        unconditional = false;
        var op = word & 0x7C000000u;
        if (op != 0x14000000u) return false; // B or BL; conditional forms are excluded.

        var imm26 = (int)(word & 0x03FFFFFFu);
        if ((imm26 & 0x02000000) != 0) imm26 |= unchecked((int)0xFC000000);
        target = address + (imm26 << 2);
        unconditional = (word & 0x80000000u) == 0; // B (BL has bit31 set).
        return true;
    }

    private static bool IsRet(uint word) => (word & 0xFFFFFC1Fu) == 0xD65F0000u;

    private static ulong ExtractTargetAddress(in Instruction instruction)
    {
        switch (instruction.Op0Kind)
        {
            case OpKind.NearBranch16:
                return instruction.NearBranch16;
            case OpKind.NearBranch32:
                return instruction.NearBranch32;
            case OpKind.NearBranch64:
                return instruction.NearBranch64;
            case OpKind.FarBranch16:
                return instruction.FarBranch16;
            case OpKind.FarBranch32:
                return instruction.FarBranch32;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }
}
