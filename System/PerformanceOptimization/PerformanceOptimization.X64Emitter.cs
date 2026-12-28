using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Threading;

namespace OmniToolbox.TreePublic;

public sealed partial class PerformanceOptimization
{
    internal enum Reg64 : byte
    {
        Rax = 0,
        Rcx = 1,
        Rdx = 2,
        Rbx = 3,
        Rsp = 4,
        Rbp = 5,
        Rsi = 6,
        Rdi = 7,
        R8  = 8,
        R9  = 9,
        R10 = 10,
        R11 = 11,
        R12 = 12,
        R13 = 13,
        R14 = 14,
        R15 = 15
    }

    internal enum CondCode : byte
    {
        B  = 0x82,
        Ae = 0x83,
        E  = 0x84,
        Ne = 0x85,
        Be = 0x86,
        A  = 0x87,
        L  = 0x8C,
        Ge = 0x8D,
        Le = 0x8E,
        G  = 0x8F
    }

    internal sealed class AsmLabel
    {
        internal int Position = -1;
    }

    internal sealed unsafe class X64Emitter
    {
        private readonly nint                           baseAddress;
        private readonly List<byte>                    bytes  = new(2048);
        private readonly List<(int FixupOff, AsmLabel)> fixups = new(64);

        public X64Emitter(nint baseAddress = 0) => this.baseAddress = baseAddress;

        public int Position => bytes.Count;

        public AsmLabel DefineLabel() => new();

        public void Bind(AsmLabel label)
        {
            if (label.Position >= 0)
            {
                throw new InvalidOperationException("Label already bound.");
            }

            label.Position = bytes.Count;
        }

        public void Align16()
        {
            while ((bytes.Count & 0xF) != 0)
            {
                bytes.Add(0xCC);
            }
        }

        public void EmitRaw(ReadOnlySpan<byte> raw)
        {
            for (var i = 0; i < raw.Length; i++)
            {
                bytes.Add(raw[i]);
            }
        }

        public void Pause() { bytes.Add(0xF3); bytes.Add(0x90); }
        public void Ret()   => bytes.Add(0xC3);

        public void Push(Reg64 reg)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add((byte)(0x50 | ((int)reg & 7)));
        }

        public void Pop(Reg64 reg)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add((byte)(0x58 | ((int)reg & 7)));
        }

        public void Mov64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x89);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Mov32(Reg64 dst, Reg64 src)
        {
            EmitRexIfNeeded(reg: src, rm: dst);
            bytes.Add(0x89);
            bytes.Add(ModRmReg(src, dst));
        }

        public void MovImm64(Reg64 dst, long imm64)
        {
            bytes.Add((byte)(0x48 | ((int)dst >> 3)));
            bytes.Add((byte)(0xB8 | ((int)dst & 7)));
            EmitInt64(imm64);
        }

        public void MovImm32(Reg64 dst, int imm32)
        {
            if ((int)dst >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add((byte)(0xB8 | ((int)dst & 7)));
            EmitInt32(imm32);
        }

        public void Xor32(Reg64 dst, Reg64 src)
        {
            EmitRexIfNeeded(reg: src, rm: dst);
            bytes.Add(0x31);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Xor64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x31);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Or64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x09);
            bytes.Add(ModRmReg(src, dst));
        }

        public void And64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x21);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Add64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x01);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Sub64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: dst);
            bytes.Add(0x29);
            bytes.Add(ModRmReg(src, dst));
        }

        public void Sub32(Reg64 dst, Reg64 src)
        {
            EmitRexIfNeeded(reg: src, rm: dst);
            bytes.Add(0x29);
            bytes.Add(ModRmReg(src, dst));
        }

        public void AddImm64(Reg64 dst, int imm32)
        {
            EmitRex(w: true, rm: dst);
            if (imm32 is >= sbyte.MinValue and <= sbyte.MaxValue)
            {
                bytes.Add(0x83);
                bytes.Add((byte)(0xC0 | ((int)dst & 7)));
                bytes.Add((byte)(sbyte)imm32);
                return;
            }

            bytes.Add(0x81);
            bytes.Add((byte)(0xC0 | ((int)dst & 7)));
            EmitInt32(imm32);
        }

        public void SubImm64(Reg64 dst, int imm32)
        {
            EmitRex(w: true, rm: dst);
            if (imm32 is >= sbyte.MinValue and <= sbyte.MaxValue)
            {
                bytes.Add(0x83);
                bytes.Add((byte)(0xE8 | ((int)dst & 7)));
                bytes.Add((byte)(sbyte)imm32);
                return;
            }

            bytes.Add(0x81);
            bytes.Add((byte)(0xE8 | ((int)dst & 7)));
            EmitInt32(imm32);
        }

        public void Inc32(Reg64 reg)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xFF);
            bytes.Add((byte)(0xC0 | ((int)reg & 7)));
        }

        public void Dec32(Reg64 reg)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xFF);
            bytes.Add((byte)(0xC8 | ((int)reg & 7)));
        }

        public void Imul64(Reg64 dst, Reg64 src)
        {
            EmitRex(w: true, reg: dst, rm: src);
            bytes.Add(0x0F);
            bytes.Add(0xAF);
            bytes.Add(ModRmReg(dst, src));
        }

        public void Imul32Imm(Reg64 dst, Reg64 src, int imm32)
        {
            EmitRexIfNeeded(reg: dst, rm: src);
            bytes.Add(0x69);
            bytes.Add(ModRmReg(dst, src));
            EmitInt32(imm32);
        }

        public void Shl64(Reg64 dst, byte count)
        {
            EmitRex(w: true, rm: dst);
            bytes.Add(0xC1);
            bytes.Add((byte)(0xE0 | ((int)dst & 7)));
            bytes.Add(count);
        }

        public void Shl64ByCl(Reg64 dst)
        {
            EmitRex(w: true, rm: dst);
            bytes.Add(0xD3);
            bytes.Add((byte)(0xE0 | ((int)dst & 7)));
        }

        public void Shr64(Reg64 dst, byte count)
        {
            EmitRex(w: true, rm: dst);
            bytes.Add(0xC1);
            bytes.Add((byte)(0xE8 | ((int)dst & 7)));
            bytes.Add(count);
        }

        public void Shr32(Reg64 dst, byte count)
        {
            if ((int)dst >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xC1);
            bytes.Add((byte)(0xE8 | ((int)dst & 7)));
            bytes.Add(count);
        }

        public void And32Imm(Reg64 dst, int imm32)
        {
            if ((int)dst >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0x81);
            bytes.Add((byte)(0xE0 | ((int)dst & 7)));
            EmitInt32(imm32);
        }

        public void And64Mem(Reg64 dst, Reg64 baseReg, int disp)
        {
            EmitRex(w: true, reg: dst, rm: baseReg);
            bytes.Add(0x23);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load64(Reg64 dst, Reg64 baseReg, int disp = 0)
        {
            EmitRex(w: true, reg: dst, rm: baseReg);
            bytes.Add(0x8B);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load32(Reg64 dst, Reg64 baseReg, int disp = 0)
        {
            EmitRexIfNeeded(reg: dst, rm: baseReg);
            bytes.Add(0x8B);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load8ZeroExtend(Reg64 dst, Reg64 baseReg, int disp = 0)
        {
            EmitRexIfNeeded(reg: dst, rm: baseReg);
            bytes.Add(0x0F);
            bytes.Add(0xB6);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load16ZeroExtend(Reg64 dst, Reg64 baseReg, int disp = 0)
        {
            EmitRexIfNeeded(reg: dst, rm: baseReg);
            bytes.Add(0x0F);
            bytes.Add(0xB7);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load16SignExtend(Reg64 dst, Reg64 baseReg, int disp = 0)
        {
            EmitRexIfNeeded(reg: dst, rm: baseReg);
            bytes.Add(0x0F);
            bytes.Add(0xBF);
            EmitMemModRm((int)dst & 7, baseReg, disp);
        }

        public void Load16ZeroExtendIndexed2(Reg64 dst, Reg64 baseReg, Reg64 idxReg)
        {
            if (idxReg == Reg64.Rsp)
            {
                throw new ArgumentException("RSP cannot be used as SIB index register.", nameof(idxReg));
            }

            EmitRexIfNeeded(reg: dst, index: idxReg, rm: baseReg);
            bytes.Add(0x0F);
            bytes.Add(0xB7);
            EmitSibIndexed2((int)dst & 7, baseReg, idxReg);
        }

        public void Store16Indexed2(Reg64 baseReg, Reg64 idxReg, Reg64 src)
        {
            if (idxReg == Reg64.Rsp)
            {
                throw new ArgumentException("RSP cannot be used as SIB index register.", nameof(idxReg));
            }

            bytes.Add(0x66);
            EmitRexIfNeeded(reg: src, index: idxReg, rm: baseReg);
            bytes.Add(0x89);
            EmitSibIndexed2((int)src & 7, baseReg, idxReg);
        }

        public void Load64Indexed8(Reg64 dst, Reg64 baseReg, Reg64 idxReg)
        {
            if (idxReg == Reg64.Rsp)
            {
                throw new ArgumentException("RSP cannot be used as SIB index register.", nameof(idxReg));
            }

            EmitRex(w: true, reg: dst, index: idxReg, rm: baseReg);
            bytes.Add(0x8B);
            EmitSibIndexed8((int)dst & 7, baseReg, idxReg);
        }

        public void Load64Indexed8Disp8(Reg64 dst, Reg64 baseReg, Reg64 idxReg, sbyte disp8)
        {
            if (idxReg == Reg64.Rsp)
            {
                throw new ArgumentException("RSP cannot be used as SIB index register.", nameof(idxReg));
            }

            EmitRex(w: true, reg: dst, index: idxReg, rm: baseReg);
            bytes.Add(0x8B);
            var baseLow = (int)baseReg & 7;
            var idxLow  = (int)idxReg & 7;
            bytes.Add((byte)(0x44 | (((int)dst & 7) << 3)));
            bytes.Add((byte)(0xC0 | (idxLow << 3) | baseLow));
            bytes.Add((byte)disp8);
        }

        public void Store64Indexed8(Reg64 baseReg, Reg64 idxReg, Reg64 src)
        {
            if (idxReg == Reg64.Rsp)
            {
                throw new ArgumentException("RSP cannot be used as SIB index register.", nameof(idxReg));
            }

            EmitRex(w: true, reg: src, index: idxReg, rm: baseReg);
            bytes.Add(0x89);
            EmitSibIndexed8((int)src & 7, baseReg, idxReg);
        }

        public void Store64(Reg64 baseReg, int disp, Reg64 src)
        {
            EmitRex(w: true, reg: src, rm: baseReg);
            bytes.Add(0x89);
            EmitMemModRm((int)src & 7, baseReg, disp);
        }

        public void Store32(Reg64 baseReg, int disp, Reg64 src)
        {
            EmitRexIfNeeded(reg: src, rm: baseReg);
            bytes.Add(0x89);
            EmitMemModRm((int)src & 7, baseReg, disp);
        }

        public void Store32Imm(Reg64 baseReg, int disp, int imm32)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xC7);
            EmitMemModRm(0, baseReg, disp);
            EmitInt32(imm32);
        }

        public void Store8Imm(Reg64 baseReg, int disp, byte imm8)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xC6);
            EmitMemModRm(0, baseReg, disp);
            bytes.Add(imm8);
        }

        public void LoadGs32(Reg64 dst, int disp32)
        {
            bytes.Add(0x65);
            if ((int)dst >= 8)
            {
                bytes.Add(0x44);
            }

            bytes.Add(0x8B);
            bytes.Add((byte)(0x04 | (((int)dst & 7) << 3)));
            bytes.Add(0x25);
            EmitInt32(disp32);
        }

        public void Inc64Mem(Reg64 baseReg, int disp)
        {
            EmitRex(w: true, rm: baseReg);
            bytes.Add(0xFF);
            EmitMemModRm(0, baseReg, disp);
        }

        public void LockInc64Mem(Reg64 baseReg, int disp)
        {
            bytes.Add(0xF0);
            EmitRex(w: true, rm: baseReg);
            bytes.Add(0xFF);
            EmitMemModRm(0, baseReg, disp);
        }

        public void LockDec64Mem(Reg64 baseReg, int disp)
        {
            bytes.Add(0xF0);
            EmitRex(w: true, rm: baseReg);
            bytes.Add(0xFF);
            EmitMemModRm(1, baseReg, disp);
        }

        public void LockXadd32Mem(Reg64 baseReg, int disp, Reg64 reg)
        {
            bytes.Add(0xF0);
            EmitRexIfNeeded(reg: reg, rm: baseReg);
            bytes.Add(0x0F);
            bytes.Add(0xC1);
            EmitMemModRm((int)reg & 7, baseReg, disp);
        }

        public void Cmp64(Reg64 a, Reg64 b)
        {
            EmitRex(w: true, reg: b, rm: a);
            bytes.Add(0x39);
            bytes.Add(ModRmReg(b, a));
        }

        public void Cmp32(Reg64 a, Reg64 b)
        {
            EmitRexIfNeeded(reg: b, rm: a);
            bytes.Add(0x39);
            bytes.Add(ModRmReg(b, a));
        }

        public void Cmp64Mem(Reg64 reg, Reg64 baseReg, int disp)
        {
            EmitRex(w: true, reg: reg, rm: baseReg);
            bytes.Add(0x3B);
            EmitMemModRm((int)reg & 7, baseReg, disp);
        }

        public void Cmp32Mem(Reg64 reg, Reg64 baseReg, int disp)
        {
            EmitRexIfNeeded(reg: reg, rm: baseReg);
            bytes.Add(0x3B);
            EmitMemModRm((int)reg & 7, baseReg, disp);
        }

        public void Cmp32MemImm(Reg64 baseReg, int disp, int imm32)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0x81);
            EmitMemModRm(7, baseReg, disp);
            EmitInt32(imm32);
        }

        public void Cmp8MemImm(Reg64 baseReg, int disp, byte imm8)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0x80);
            EmitMemModRm(7, baseReg, disp);
            bytes.Add(imm8);
        }

        public void Cmp32Imm(Reg64 reg, int imm32)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0x81);
            bytes.Add((byte)(0xF8 | ((int)reg & 7)));
            EmitInt32(imm32);
        }

        public void Test64(Reg64 a, Reg64 b)
        {
            EmitRex(w: true, reg: b, rm: a);
            bytes.Add(0x85);
            bytes.Add(ModRmReg(b, a));
        }

        public void Test32(Reg64 a, Reg64 b)
        {
            EmitRexIfNeeded(reg: b, rm: a);
            bytes.Add(0x85);
            bytes.Add(ModRmReg(b, a));
        }

        public void Test32Imm(Reg64 reg, int imm32)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xF7);
            bytes.Add((byte)(0xC0 | ((int)reg & 7)));
            EmitInt32(imm32);
        }

        public void Sete(Reg64 reg)
        {
            if ((int)reg >= 4)
            {
                bytes.Add((byte)(0x40 | ((int)reg >> 3)));
            }

            bytes.Add(0x0F);
            bytes.Add(0x94);
            bytes.Add((byte)(0xC0 | ((int)reg & 7)));
        }

        public void CallMem64(Reg64 baseReg, int disp = 0)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xFF);
            EmitMemModRm(2, baseReg, disp);
        }

        public void JmpReg(Reg64 reg)
        {
            if ((int)reg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xFF);
            bytes.Add((byte)(0xE0 | ((int)reg & 7)));
        }

        public void JmpMem64(Reg64 baseReg, int disp = 0)
        {
            if ((int)baseReg >= 8)
            {
                bytes.Add(0x41);
            }

            bytes.Add(0xFF);
            EmitMemModRm(4, baseReg, disp);
        }

        public void CallLabel(AsmLabel label)
        {
            bytes.Add(0xE8);
            fixups.Add((bytes.Count, label));
            EmitInt32(0);
        }

        public void Jmp(AsmLabel label)
        {
            bytes.Add(0xE9);
            fixups.Add((bytes.Count, label));
            EmitInt32(0);
        }

        public void Jcc(CondCode cond, AsmLabel label)
        {
            bytes.Add(0x0F);
            bytes.Add((byte)cond);
            fixups.Add((bytes.Count, label));
            EmitInt32(0);
        }

        public void JmpAbs(nint target)
        {
            // 当代码页位于目标 +-2GiB 范围内时优先输出 5 字节 E9 rel32，避免代码页混入原始 8 字节指针导致外部反汇编扫描错位。
            if (baseAddress != nint.Zero)
            {
                var rel = target - (baseAddress + bytes.Count + 5L);
                if (rel is >= int.MinValue and <= int.MaxValue)
                {
                    bytes.Add(0xE9);
                    EmitInt32((int)rel);
                    return;
                }
            }

            // FF 25 00 00 00 00 [abs64]：超出 +-2GiB 时不破坏任何寄存器或标志位的 RIP 相对间接跳转。
            bytes.Add(0xFF);
            bytes.Add(0x25);
            EmitInt32(0);
            EmitInt64(target);
        }

        public byte[] Build()
        {
            var result = bytes.ToArray();
            foreach (var (fixupOff, label) in fixups)
            {
                if (label.Position < 0)
                {
                    throw new InvalidOperationException("Unbound assembly label.");
                }

                var rel = label.Position - (fixupOff + 4);
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(fixupOff, 4), rel);
            }

            return result;
        }

        private void EmitRex(bool w, Reg64 reg = 0, Reg64 index = 0, Reg64 rm = 0)
        {
            byte rex = 0x40;
            if (w)
            {
                rex |= 0x08;
            }

            if ((int)reg >= 8)
            {
                rex |= 0x04;
            }

            if ((int)index >= 8)
            {
                rex |= 0x02;
            }

            if ((int)rm >= 8)
            {
                rex |= 0x01;
            }

            bytes.Add(rex);
        }

        private void EmitRexIfNeeded(Reg64 reg = 0, Reg64 index = 0, Reg64 rm = 0)
        {
            byte rex = 0x40;
            if ((int)reg >= 8)
            {
                rex |= 0x04;
            }

            if ((int)index >= 8)
            {
                rex |= 0x02;
            }

            if ((int)rm >= 8)
            {
                rex |= 0x01;
            }

            if (rex != 0x40)
            {
                bytes.Add(rex);
            }
        }

        private static byte ModRmReg(Reg64 reg, Reg64 rm) =>
            (byte)(0xC0 | (((int)reg & 7) << 3) | ((int)rm & 7));

        private void EmitMemModRm(int regField, Reg64 baseReg, int disp)
        {
            var rm = (int)baseReg & 7;
            if (disp == 0 && rm != 5)
            {
                bytes.Add((byte)((regField << 3) | rm));
                if (rm == 4)
                {
                    bytes.Add(0x24);
                }

                return;
            }

            if (disp is >= sbyte.MinValue and <= sbyte.MaxValue)
            {
                bytes.Add((byte)(0x40 | (regField << 3) | rm));
                if (rm == 4)
                {
                    bytes.Add(0x24);
                }

                bytes.Add((byte)(sbyte)disp);
                return;
            }

            bytes.Add((byte)(0x80 | (regField << 3) | rm));
            if (rm == 4)
            {
                bytes.Add(0x24);
            }

            EmitInt32(disp);
        }

        private void EmitSibIndexed8(int regField, Reg64 baseReg, Reg64 idxReg)
        {
            var baseLow = (int)baseReg & 7;
            var idxLow  = (int)idxReg & 7;
            var sib     = (byte)(0xC0 | (idxLow << 3) | baseLow);
            if (baseLow == 5)
            {
                bytes.Add((byte)(0x44 | (regField << 3)));
                bytes.Add(sib);
                bytes.Add(0);
                return;
            }

            bytes.Add((byte)(0x04 | (regField << 3)));
            bytes.Add(sib);
        }

        private void EmitSibIndexed2(int regField, Reg64 baseReg, Reg64 idxReg)
        {
            var baseLow = (int)baseReg & 7;
            var idxLow  = (int)idxReg & 7;
            var sib     = (byte)(0x40 | (idxLow << 3) | baseLow);
            if (baseLow == 5)
            {
                bytes.Add((byte)(0x44 | (regField << 3)));
                bytes.Add(sib);
                bytes.Add(0);
                return;
            }

            bytes.Add((byte)(0x04 | (regField << 3)));
            bytes.Add(sib);
        }

        private void EmitInt32(int value)
        {
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(buf, value);
            bytes.Add(buf[0]);
            bytes.Add(buf[1]);
            bytes.Add(buf[2]);
            bytes.Add(buf[3]);
        }

        private void EmitInt64(long value)
        {
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(buf, value);
            for (var i = 0; i < 8; i++)
            {
                bytes.Add(buf[i]);
            }
        }
    }

    internal sealed class AtomicCodePatch : IDisposable
    {
        private readonly nint   address;
        private readonly byte[] originalBytes;
        private readonly byte[] patchedBytes;
        private readonly bool   requireAtomicQword;

        public bool IsValid => address != nint.Zero && originalBytes.Length > 0 && originalBytes.Length == patchedBytes.Length;
        public bool IsEnabled { get; private set; }

        public AtomicCodePatch
        (
            nint   address,
            byte[] originalBytes,
            byte[] patchedBytes,
            bool   requireAtomicQword
        )
        {
            this.address            = address;
            this.originalBytes      = originalBytes;
            this.patchedBytes       = patchedBytes;
            this.requireAtomicQword = requireAtomicQword;
        }

        public bool Enable()
        {
            if (IsEnabled || !IsValid)
            {
                return IsEnabled;
            }

            if (!NativeMemoryHelper.TryApplyCodeBytes(address, patchedBytes, originalBytes, requireAtomicQword))
            {
                return false;
            }

            IsEnabled = true;
            return true;
        }

        public bool Disable()
        {
            if (!IsEnabled || !IsValid)
            {
                return true;
            }

            var ok = NativeMemoryHelper.TryApplyCodeBytes(address, originalBytes, patchedBytes, requireAtomicQword) ||
                     NativeMemoryHelper.VerifyBytes(address, originalBytes);
            if (ok)
            {
                IsEnabled = false;
            }

            return ok;
        }

        public void Dispose() => Disable();
    }

    // 面向 4 字节对齐且前导 >= 5 字节 0xCC 填充的函数入口的两阶段热补丁：
    // 先在 [entry - 5] 填充区写入 E9 rel32，再原子将 [entry..entry+1] 替换为 EB F9（jmp short -7）。
    // DisableEntry() 先原子恢复入口 2 字节；RestorePadding() 待在途线程排空后再还原 [entry - 5]。
    internal sealed unsafe class HotpatchJumpPatch
    {
        private static readonly byte[] Int3Padding5 = [0xCC, 0xCC, 0xCC, 0xCC, 0xCC];
        private static readonly byte[] ShortJmpBack7 = [0xEB, 0xF9];

        private readonly nint   entryAddress;
        private readonly nint   padAddress;
        private readonly byte[] origEntry2;
        private readonly byte[] padJump5;
        private bool            paddingWritten;

        public bool IsValid { get; }
        public bool IsEnabled { get; private set; }

        public HotpatchJumpPatch(nint entryAddress, nint stubAddress)
        {
            this.entryAddress = entryAddress;
            padAddress        = entryAddress != nint.Zero ? entryAddress - 5 : nint.Zero;
            origEntry2        = [];
            padJump5          = [];

            if (entryAddress == nint.Zero || stubAddress == nint.Zero || (entryAddress & 7L) > 6L)
            {
                return;
            }

            if (!NativeMemoryHelper.VerifyBytes(padAddress, Int3Padding5) ||
                !NativeMemoryHelper.TryBuildRel32Jump(padAddress, stubAddress, out padJump5))
            {
                return;
            }

            origEntry2 = new ReadOnlySpan<byte>((void*)entryAddress, 2).ToArray();
            IsValid    = true;
        }

        public bool Enable()
        {
            if (IsEnabled || !IsValid)
            {
                return IsEnabled;
            }

            if (!paddingWritten)
            {
                if (!NativeMemoryHelper.TryApplyCodeBytes(padAddress, padJump5, Int3Padding5, requireAtomicQword: false))
                {
                    return false;
                }

                paddingWritten = true;
            }

            if (!NativeMemoryHelper.TryApplyCodeBytes(entryAddress, ShortJmpBack7, origEntry2, requireAtomicQword: true))
            {
                NativeMemoryHelper.TryApplyCodeBytes(padAddress, Int3Padding5, padJump5, requireAtomicQword: false);
                paddingWritten = false;
                return false;
            }

            IsEnabled = true;
            return true;
        }

        public bool DisableEntry()
        {
            if (!IsEnabled || !IsValid)
            {
                return true;
            }

            var ok = NativeMemoryHelper.TryApplyCodeBytes(entryAddress, origEntry2, ShortJmpBack7, requireAtomicQword: true) ||
                     NativeMemoryHelper.VerifyBytes(entryAddress, origEntry2);
            if (ok)
            {
                IsEnabled = false;
            }

            return ok;
        }

        public bool RestorePadding()
        {
            if (!paddingWritten || IsEnabled)
            {
                return !IsEnabled;
            }

            var ok = NativeMemoryHelper.TryApplyCodeBytes(padAddress, Int3Padding5, padJump5, requireAtomicQword: false) ||
                     NativeMemoryHelper.VerifyBytes(padAddress, Int3Padding5);
            if (ok)
            {
                paddingWritten = false;
            }

            return ok;
        }
    }

    internal static unsafe class NativeMemoryHelper
    {
        private const uint MEM_COMMIT              = 0x00001000U;
        private const uint MEM_RESERVE             = 0x00002000U;
        private const uint MEM_RELEASE             = 0x00008000U;
        private const uint MEM_FREE                = 0x00010000U;
        private const uint PAGE_READWRITE          = 0x04U;
        private const uint PAGE_EXECUTE_READ       = 0x20U;
        private const uint PAGE_EXECUTE_READWRITE  = 0x40U;
        private const long NEAR_SEARCH_LIMIT       = 0x70000000L;
        private const long ALLOC_GRANULARITY       = 0x10000L;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public nint   BaseAddress;
            public nint   AllocationBase;
            public uint   AllocationProtect;
            public ushort PartitionID;
            public nuint  RegionSize;
            public uint   State;
            public uint   Protect;
            public uint   Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint VirtualAlloc(nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualFree(nint lpAddress, nuint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualProtect(nint lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nuint VirtualQuery(nint lpAddress, out MemoryBasicInformation lpBuffer, nuint dwLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlushInstructionCache(nint hProcess, nint lpBaseAddress, nuint dwSize);

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
        public static extern uint GetCurrentThreadID();

        [DllImport("kernel32.dll")]
        public static extern void EnterCriticalSection(nint lpCriticalSection);

        [DllImport("kernel32.dll")]
        public static extern void LeaveCriticalSection(nint lpCriticalSection);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetEvent(nint hEvent);

        public static bool TryWritePointer(nint slotAddress, nint value)
        {
            if (slotAddress == nint.Zero || !VirtualProtect(slotAddress, (nuint)sizeof(nint), PAGE_READWRITE, out var oldProt))
            {
                return false;
            }

            try
            {
                Volatile.Write(ref *(nint*)slotAddress, value);
                return true;
            }
            finally
            {
                VirtualProtect(slotAddress, (nuint)sizeof(nint), oldProt, out _);
            }
        }

        public static bool TryWriteUInt32Code(nint address, uint value)
        {
            if (address == nint.Zero || !VirtualProtect(address, sizeof(uint), PAGE_EXECUTE_READWRITE, out var oldProt))
            {
                return false;
            }

            try
            {
                Volatile.Write(ref *(uint*)address, value);
                FlushInstructionCache(GetCurrentProcess(), address, sizeof(uint));
                return true;
            }
            finally
            {
                VirtualProtect(address, sizeof(uint), oldProt, out _);
            }
        }

        public static nint AllocateReadWrite(nuint size) =>
            VirtualAlloc(nint.Zero, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);

        public static nint AllocateNearReadWrite(nint imageLow, nint imageHigh, nuint size, out bool isNear)
        {
            isNear = false;
            if (imageLow != nint.Zero && imageHigh > imageLow)
            {
                var minAddr = Math.Max(0x10000L, imageHigh - NEAR_SEARCH_LIMIT);
                var maxAddr = imageLow + NEAR_SEARCH_LIMIT - (long)size;
                var candidate = TryReserveFromRange(imageHigh, maxAddr, size);
                if (candidate == nint.Zero)
                {
                    candidate = TryReserveFromRange(minAddr, imageLow, size);
                }

                if (candidate != nint.Zero)
                {
                    isNear = true;
                    return candidate;
                }
            }

            return VirtualAlloc(nint.Zero, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        }

        public static bool SealExecuteRead(nint address, nuint size)
        {
            if (address == nint.Zero || size == 0)
            {
                return false;
            }

            if (!VirtualProtect(address, size, PAGE_EXECUTE_READ, out _))
            {
                return false;
            }

            FlushInstructionCache(GetCurrentProcess(), address, size);
            return true;
        }

        public static void Free(nint address)
        {
            if (address != nint.Zero)
            {
                VirtualFree(address, 0, MEM_RELEASE);
            }
        }

        public static bool VerifyBytes(nint address, ReadOnlySpan<byte> expected)
        {
            if (address == nint.Zero || expected.Length == 0)
            {
                return false;
            }

            var current = new ReadOnlySpan<byte>((void*)address, expected.Length);
            return current.SequenceEqual(expected);
        }

        // 优先以单次对齐 8 字节 LOCK CMPXCHG 写入，避免活跃线程读到撕裂的跳转/调用操作数；
        // 仅在调用方已持有覆盖补丁区的独占锁（如 Loop1B）时允许退回多字节写入。
        public static bool TryApplyCodeBytes
        (
            nint               target,
            ReadOnlySpan<byte> newBytes,
            ReadOnlySpan<byte> expectedCurrent,
            bool               requireAtomicQword
        )
        {
            var len = newBytes.Length;
            if (target == nint.Zero || len == 0 || expectedCurrent.Length != len)
            {
                return false;
            }

            var aligned = (nint)(target & ~7L);
            var offset  = (int)(target - aligned);
            var fitsQword = offset + len <= 8;

            if (fitsQword)
            {
                if (!VirtualProtect(aligned, 8, PAGE_EXECUTE_READWRITE, out var oldProt))
                {
                    return false;
                }

                try
                {
                    var qwordPtr = (long*)aligned;
                    while (true)
                    {
                        var before = Volatile.Read(ref *qwordPtr);
                        var after  = before;
                        for (var i = 0; i < len; i++)
                        {
                            var shift = (offset + i) * 8;
                            if ((byte)(before >> shift) != expectedCurrent[i])
                            {
                                return false;
                            }

                            after = (after & ~(0xFFL << shift)) | ((long)newBytes[i] << shift);
                        }

                        if (Interlocked.CompareExchange(ref *qwordPtr, after, before) == before)
                        {
                            break;
                        }
                    }

                    FlushInstructionCache(GetCurrentProcess(), target, (nuint)len);
                    return true;
                }
                finally
                {
                    VirtualProtect(aligned, 8, oldProt, out _);
                }
            }

            if (requireAtomicQword)
            {
                return false;
            }

            if (!VirtualProtect(target, (nuint)len, PAGE_EXECUTE_READWRITE, out var prevProt))
            {
                return false;
            }

            try
            {
                if (!VerifyBytes(target, expectedCurrent))
                {
                    return false;
                }

                var dst = new Span<byte>((void*)target, len);
                newBytes.CopyTo(dst);
                FlushInstructionCache(GetCurrentProcess(), target, (nuint)len);
                return true;
            }
            finally
            {
                VirtualProtect(target, (nuint)len, prevProt, out _);
            }
        }

        public static bool TryBuildRel32Jump(nint site, nint target, out byte[] bytes)
        {
            bytes = [];
            if (site == nint.Zero || target == nint.Zero)
            {
                return false;
            }

            var rel = target - (site + 5L);
            if (rel is < int.MinValue or > int.MaxValue)
            {
                return false;
            }

            bytes = new byte[5];
            bytes[0] = 0xE9;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1, 4), (int)rel);
            return true;
        }

        public static bool TryBuildRel32Disp(nint callInsnSite, nint target, out byte[] dispBytes)
        {
            dispBytes = [];
            if (callInsnSite == nint.Zero || target == nint.Zero)
            {
                return false;
            }

            var rel = target - (callInsnSite + 5L);
            if (rel is < int.MinValue or > int.MaxValue)
            {
                return false;
            }

            dispBytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(dispBytes, (int)rel);
            return true;
        }

        private static nint TryReserveFromRange(long start, long end, nuint size)
        {
            var cursor   = AlignUp(start, ALLOC_GRANULARITY);
            var infoSize = (nuint)sizeof(MemoryBasicInformation);

            while (cursor + (long)size < end)
            {
                if (VirtualQuery((nint)cursor, out var mbi, infoSize) == 0)
                {
                    break;
                }

                var regionEnd = mbi.BaseAddress + (long)mbi.RegionSize;
                if (mbi.State == MEM_FREE)
                {
                    var alignedBase = AlignUp(Math.Max(cursor, mbi.BaseAddress), ALLOC_GRANULARITY);
                    if (alignedBase + (long)size <= regionEnd && alignedBase + (long)size < end)
                    {
                        var allocated = VirtualAlloc((nint)alignedBase, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                        if (allocated != nint.Zero)
                        {
                            return allocated;
                        }
                    }
                }

                if (regionEnd <= cursor)
                {
                    break;
                }

                cursor = AlignUp(regionEnd, ALLOC_GRANULARITY);
            }

            return nint.Zero;
        }

        private static long AlignUp(long value, long alignment) =>
            (value + alignment - 1L) & ~(alignment - 1L);
    }
}
