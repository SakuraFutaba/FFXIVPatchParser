using Iced.Intel;

namespace FFXIVPatchParser.Desktop;

internal static class AssemblyInstructionDescription
{
    // 悬浮时才读取解码器的操作数、寄存器和标志位元数据，无需预扫汇编列表。
    [ThreadStatic] private static InstructionInfoFactory? infoFactory;
    [ThreadStatic] private static IntelFormatter? hexFormatter;
    [ThreadStatic] private static IntelFormatter? decimalFormatter;

    internal static IReadOnlyList<string> Describe(ClientFunctionInstruction row, bool hexadecimal, ClientFunctionIndex? index = null)
    {
        var instruction = row.Encoding;
        if (instruction.IsInvalid) return ["当前位置的字节无法解码为有效的 x64 指令。"];

        var lines = new List<string>(7);
        var operation = Operation(instruction);
        lines.Add(operation ?? $"编码形式  {instruction.OpCode.ToInstructionString()}");
        if (Flow(row, operation == null) is { } flow) lines.Add(flow);
        var formatter = hexadecimal ? hexFormatter ??= MakeFormatter(NumberBase.Hexadecimal)
            : decimalFormatter ??= MakeFormatter(NumberBase.Decimal);
        ref readonly var info = ref (infoFactory ??= new()).GetInfo(in instruction);
        var operands = new List<string>();
        var output = new StringOutput();
        for (int i = 0; i < formatter.GetOperandCount(in instruction); i++)
        {
            int operand = formatter.GetInstructionOperand(in instruction, i);
            if (operand < 0) continue;
            var kind = instruction.GetOpKind(operand);
            bool branch = kind is OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64
                or OpKind.FarBranch16 or OpKind.FarBranch32;
            if (branch && row.TargetRva.HasValue) continue;
            var access = branch ? "目标" : Access(info.GetOpAccess(operand));
            if (access == null) continue;
            string text;
            if (index != null) text = index.FormatInstructionOperand(row, i, hexadecimal);
            else
            {
                var operandFormatter = branch || kind == OpKind.Memory && instruction.IsIPRelativeMemoryOperand
                    ? hexFormatter ??= MakeFormatter(NumberBase.Hexadecimal) : formatter;
                operandFormatter.FormatOperand(in instruction, output, i);
                text = output.ToStringAndReset();
            }
            operands.Add($"{text}  {access}");
        }
        if (operands.Count != 0) lines.Add(string.Join(" · ", operands));
        if (operation == null || operands.Count == 0 || instruction.IsStackInstruction || instruction.IsStringInstruction)
        {
            var registers = new List<string>();
            foreach (var register in info.GetUsedRegisters())
            {
                if (Access(register.Access) is { } access)
                    registers.Add($"{register.Register.ToString().ToLowerInvariant()}  {access}");
            }
            if (registers.Count != 0)
                lines.Add("寄存器  " + string.Join(" · ", registers.Take(8)) + (registers.Count > 8 ? " · …" : ""));
            if (operands.Count == 0 && info.GetUsedMemory().GetEnumerator().MoveNext())
                lines.Add("访问隐含内存操作数。");
        }
        var flags = new List<string>();
        if (instruction.RflagsRead != RflagsBits.None) flags.Add($"读取 {instruction.RflagsRead}");
        if (instruction.RflagsWritten != RflagsBits.None) flags.Add($"更新 {instruction.RflagsWritten}");
        if (instruction.RflagsCleared != RflagsBits.None) flags.Add($"清零 {instruction.RflagsCleared}");
        if (instruction.RflagsSet != RflagsBits.None) flags.Add($"置位 {instruction.RflagsSet}");
        if (instruction.RflagsUndefined != RflagsBits.None) flags.Add($"未定义 {instruction.RflagsUndefined}");
        if (flags.Count != 0) lines.Add("标志位  " + string.Join(" · ", flags));
        if (instruction.HasLockPrefix) lines.Add("LOCK 前缀使内存的读改写具有原子性。");
        if (instruction.IsStringInstruction && (instruction.HasRepPrefix || instruction.HasRepnePrefix))
            lines.Add("重复执行字符串操作，计数归零时停止。比较和扫描也会按前缀检查零标志。");
        return lines;
    }

    private static IntelFormatter MakeFormatter(NumberBase numberBase)
    {
        var formatter = new IntelFormatter();
        formatter.Options.NumberBase = numberBase;
        formatter.Options.HexPrefix = "0x";
        formatter.Options.HexSuffix = "";
        formatter.Options.SmallHexNumbersInDecimal = false;
        formatter.Options.BranchLeadingZeros = false;
        return formatter;
    }

    private static string? Access(OpAccess value) => value switch
    {
        OpAccess.Read => "读取",
        OpAccess.CondRead => "条件读取",
        OpAccess.Write => "写入",
        OpAccess.CondWrite => "条件写入",
        OpAccess.ReadWrite => "读写",
        OpAccess.ReadCondWrite => "读取、条件写入",
        OpAccess.NoMemAccess => "使用地址",
        _ => null
    };

    private static string? Flow(ClientFunctionInstruction row, bool needsSummary)
    {
        static string? Address(uint? value) => value is { } rva ? $"0x{rva:X}" : null;
        string? target = Address(row.TargetRva);
        return row.Encoding.FlowControl switch
        {
            FlowControl.ConditionalBranch => Address(row.FallThroughRva) is { } next
                ? $"跳转目标  {target ?? "地址未解析"} · 条件不满足时继续到 {next}"
                : $"跳转目标  {target ?? "地址未解析"}",
            FlowControl.UnconditionalBranch => target == null ? "直接跳转" : $"跳转目标  {target}",
            FlowControl.IndirectBranch => "间接跳转，运行时读取目标地址。",
            FlowControl.Call => target == null ? "直接调用" : $"调用目标  {target}",
            FlowControl.IndirectCall => "间接调用，运行时读取目标地址。",
            FlowControl.Return when needsSummary => "控制流返回。",
            FlowControl.Interrupt when needsSummary => "控制流进入中断处理。",
            FlowControl.Exception when needsSummary => "执行时产生异常。",
            FlowControl.XbeginXabortXend when target != null => $"事务中止时跳到  {target}",
            _ => null
        };
    }

    private static string? Operation(Instruction instruction)
    {
        string mnemonic = instruction.Mnemonic.ToString().ToLowerInvariant();
        var condition = Condition(instruction.ConditionCode);
        if (condition != null)
        {
            if (instruction.IsJccShortOrNear) return $"当 {condition} 时执行跳转。";
            if (mnemonic.StartsWith("cmov", StringComparison.Ordinal))
                return $"当 {condition} 时，把源值复制到目标寄存器。";
            if (mnemonic.StartsWith("set", StringComparison.Ordinal))
                return $"当 {condition} 时把目标字节设为 1，否则设为 0。";
        }

        if (instruction.IsStringInstruction)
        {
            return mnemonic[..^1] switch
            {
                "movs" => "把源地址处的一个元素复制到目标地址，再移动源和目标指针。",
                "stos" => "把累加寄存器写到目标地址，再移动目标指针。",
                "lods" => "把源地址处的一个元素读入累加寄存器，再移动源指针。",
                "cmps" => "比较源和目标地址处的元素，更新标志位并移动两个指针。",
                "scas" => "比较累加寄存器和目标地址处的元素，更新标志位并移动目标指针。",
                "ins" => "从 I/O 端口读一个元素到目标内存，再移动目标指针。",
                "outs" => "把源内存中的一个元素写到 I/O 端口，再移动源指针。",
                _ => null
            };
        }

        var description = mnemonic switch
        {
            "mov" or "movabs" => "把源值复制到目标。",
            "movzx" => "把源值零扩展到目标宽度，再复制到目标寄存器。",
            "movsx" or "movsxd" => "把源值符号扩展到目标宽度，再复制到目标寄存器。",
            "lea" => "计算内存操作数的有效地址，并把地址写入目标寄存器。",
            "xchg" => "交换两个操作数的值。操作数包含内存时使用原子的交换。",
            "xadd" => "把两个值相加写入第一个操作数，并把其原值复制到第二个操作数。",
            "cmpxchg" => "比较累加寄存器和目标。相等时把源写入目标，否则把目标读入累加寄存器。",
            "cmpxchg8b" or "cmpxchg16b" => "比较内存中的多字节值和累加寄存器对。相等时用另一寄存器对替换，否则把内存值读入用于比较的寄存器对。",
            "add" => "把两个整数相加，结果写入目标。",
            "adc" => "把两个整数及当前进位标志相加，结果写入目标。",
            "adcx" => "把两个整数及进位标志 CF 相加，并更新进位标志。",
            "adox" => "把两个整数及溢出标志 OF 相加，并用 OF 保存进位。",
            "sub" => "目标值减去源值，结果写回目标。",
            "sbb" => "目标值减去源值及当前借位标志，结果写回目标。",
            "cmp" => "按减法比较两个整数，保留原值，更新标志位。",
            "inc" => "把目标值加一，保留进位标志。",
            "dec" => "把目标值减一，保留进位标志。",
            "neg" => "把目标值替换为它的二进制补码相反数。",
            "mul" => "执行无符号整数乘法，把结果写入累加寄存器或寄存器对。",
            "imul" => "执行有符号整数乘法。结果按操作数形式写入目标寄存器或隐含寄存器对。",
            "mulx" => "将隐含的 EDX 或 RDX 与显式源相乘，分别写入高半和低半结果。",
            "div" => "执行无符号整数除法，分别保存商和余数。",
            "idiv" => "执行有符号整数除法，分别保存商和余数。",
            "and" => "按位与，结果写回目标。",
            "andn" => "先对第一个源取反，再与第二个源按位相与。",
            "or" => "按位或，结果写回目标。",
            "xor" => "按位异或，结果写回目标。",
            "not" => "翻转目标值的每一位。",
            "test" => "按位与两个值，仅用结果更新标志位。",
            "shl" or "sal" or "shlx" => "向左移位，低位补零。",
            "shr" or "shrx" => "逻辑右移，高位补零。",
            "sar" or "sarx" => "算术右移，高位填入原符号位。",
            "shld" => "将目标向左移位，低位补入源的高位。",
            "shrd" => "将目标向右移位，高位补入源的低位。",
            "rol" => "向左循环移位。",
            "ror" or "rorx" => "向右循环移位。",
            "rcl" => "把进位标志和目标值看成一个整体，向左循环移位。",
            "rcr" => "把进位标志和目标值看成一个整体，向右循环移位。",
            "bt" => "读取指定的位并复制到进位标志。",
            "btc" => "把指定位的原值复制到进位标志，再翻转该位。",
            "btr" => "把指定位的原值复制到进位标志，再清除该位。",
            "bts" => "把指定位的原值复制到进位标志，再设置该位。",
            "bsf" => "查找最低的置位并写入其索引。源值为零时由零标志指示。",
            "bsr" => "查找最高的置位并写入其索引。源值为零时由零标志指示。",
            "lzcnt" => "统计从最高位开始连续为零的位数。",
            "tzcnt" => "统计从最低位开始连续为零的位数。",
            "popcnt" => "统计源值中为一的位数。",
            "bswap" => "反转寄存器中各个字节的顺序。",
            "cbw" or "cwde" or "cdqe" => "将累加寄存器的较窄值符号扩展到较宽的同系列寄存器。",
            "cwd" or "cdq" or "cqo" => "将累加寄存器的值符号扩展到数据寄存器对。",
            "push" or "pushf" or "pushfd" or "pushfq" => "递减栈指针，将操作数或标志寄存器压栈。",
            "pop" or "popf" or "popfd" or "popfq" => "从栈顶读出值并推进栈指针，结果写入目标或标志寄存器。",
            "enter" => "为过程建立栈帧。",
            "leave" => "用帧指针恢复栈指针，并弹出上一层帧指针。",
            "jmp" => "把执行位置改为目标地址。",
            "call" => "保存返回地址并开始执行目标函数。",
            "ret" or "retf" => "从栈中取出返回地址，回到调用方。",
            "iret" or "iretd" or "iretq" => "恢复中断栈帧中的执行位置及标志，从中断处理返回。",
            "int" or "int1" or "int3" or "into" => "触发软件中断或陷阱。",
            "syscall" or "sysenter" => "切换到系统调用入口，由操作系统处理。",
            "sysret" or "sysexit" => "从系统调用返回用户态。",
            "loop" => "递减计数寄存器，计数仍非零时跳转。",
            "loope" => "递减计数寄存器，计数非零且零标志置位时跳转。",
            "loopne" => "递减计数寄存器，计数非零且零标志清零时跳转。",
            "jcxz" or "jecxz" or "jrcxz" => "当指定宽度的计数寄存器为零时跳转。",
            "clc" or "stc" or "cmc" => "清除、设置或翻转进位标志，由助记符决定。",
            "cld" => "清除方向标志，字符串指令使指针向更高的地址移动。",
            "std" => "设置方向标志，字符串指令使指针向更低的地址移动。",
            "sahf" => "把 AH 的一部分位写入状态标志。",
            "lahf" => "把一部分状态标志保存到 AH。",
            "nop" => "向前推进执行位置，不进行计算或内存数据访问。",
            "pause" => "向处理器提示正在执行自旋等待。",
            "endbr64" or "endbr32" => "标记受间接分支跟踪保护的有效入口。",
            "ud0" or "ud1" or "ud2" => "触发无效操作码异常。",
            "xbegin" => "开始受限事务执行，并指定事务中止时的回退位置。",
            "xend" => "尝试提交当前事务。",
            "xabort" => "中止当前事务，并将立即数作为中止代码。",
            "xtest" => "检测当前是否在事务内，并以零标志返回结果。",
            "cpuid" => "根据输入功能编号读取处理器标识和特性。",
            "rdtsc" or "rdtscp" => "读取处理器时间戳计数器。",
            "xgetbv" => "读取 ECX 指定的扩展控制寄存器，将结果写入 EDX 和 EAX。",
            "lfence" => "在内存加载等操作之间建立顺序屏障。",
            "sfence" => "在内存写入之间建立顺序屏障。",
            "mfence" => "在内存读取和写入之间建立顺序屏障。",
            "prefetchnta" or "prefetcht0" or "prefetcht1" or "prefetcht2" or "prefetchw" or "prefetchwt1" => "提示处理器预先把指定地址附近的数据载入缓存。",
            "clflush" or "clflushopt" => "写回有修改的缓存行并将该地址的缓存行失效。",
            "clwb" => "将有修改的缓存行写回内存，缓存行可能保留。",
            "vzeroupper" => "清零受该指令影响的向量寄存器高位，保留低 128 位。",
            "vzeroall" => "清零由该指令处理的向量寄存器。",
            "emms" => "把 x87 寄存器标记为空，结束 MMX 状态。",
            "fld" => "把浮点数压入 x87 寄存器栈。",
            "fst" => "复制 x87 栈顶浮点数。",
            "fstp" => "保存 x87 栈顶浮点数并弹栈。",
            "fild" => "把整数转换成浮点数，再压入 x87 寄存器栈。",
            "fist" or "fistp" or "fisttp" => "把 x87 栈顶浮点数转换为整数并保存。带弹栈形式会移除栈顶。",
            _ => null
        };
        return description ?? VectorOperation(mnemonic.StartsWith('v') ? mnemonic[1..] : mnemonic);
    }

    private static string? VectorOperation(string name)
    {
        return name switch
        {
            "movaps" or "movapd" or "movdqa" or "movdqa32" or "movdqa64" => "复制向量值。内存操作数要求按指令宽度对齐。",
            "movups" or "movupd" or "movdqu" or "movdqu8" or "movdqu16" or "movdqu32" or "movdqu64" => "复制向量值，支持未对齐的内存地址。",
            "movss" or "movsd" or "movd" or "movq" => "传送一个标量值，目标的其余位按具体编码保留、复制或清零。",
            "movntdq" or "movnti" or "movntps" or "movntpd" => "使用非临时写入提示，将值存到内存。",
            "movhlps" or "movlhps" or "movhps" or "movlps" or "movhpd" or "movlpd" => "把向量的指定半部分与寄存器或内存之间传送。",
            "addss" or "addsd" or "addps" or "addpd" => "浮点加法。标量形式处理低位元素，打包形式逐元素计算。",
            "haddps" or "haddpd" => "分别在两个向量源内将相邻浮点元素两两相加。",
            "hsubps" or "hsubpd" => "分别在两个向量源内让前一浮点元素减去后一元素。",
            "subss" or "subsd" or "subps" or "subpd" => "浮点减法。标量形式处理低位元素，打包形式逐元素计算。",
            "mulss" or "mulsd" or "mulps" or "mulpd" => "浮点乘法。标量形式处理低位元素，打包形式逐元素计算。",
            "divss" or "divsd" or "divps" or "divpd" => "浮点除法。标量形式处理低位元素，打包形式逐元素计算。",
            "minss" or "minsd" or "minps" or "minpd" => "比较浮点数并取较小值。遇到 NaN 或符号不同的零时使用指令定义的选取规则。",
            "maxss" or "maxsd" or "maxps" or "maxpd" => "比较浮点数并取较大值。遇到 NaN 或符号不同的零时使用指令定义的选取规则。",
            "sqrtss" or "sqrtsd" or "sqrtps" or "sqrtpd" => "计算浮点平方根。",
            "rcpss" or "rcpps" => "近似计算浮点倒数。",
            "rsqrtss" or "rsqrtps" => "近似计算浮点平方根的倒数。",
            "ucomiss" or "ucomisd" or "comiss" or "comisd" => "比较两个浮点标量，把大小或无序结果写入标志位。",
            "cmpss" or "cmpsd" or "cmpps" or "cmppd" => "按立即数指定的谓词比较浮点元素，把结果写成位掩码。",
            "andps" or "andpd" or "pand" or "pandd" or "pandq" => "对向量的各位执行按位与。",
            "andnps" or "andnpd" or "pandn" or "pandnd" or "pandnq" => "对第一个向量源取反，再按位与第二个源。",
            "orps" or "orpd" or "por" or "pord" or "porq" => "对向量的各位执行按位或。",
            "xorps" or "xorpd" or "pxor" or "pxord" or "pxorq" => "对向量的各位执行按位异或。",
            "paddb" or "paddw" or "paddd" or "paddq" => "对应的整数元素相加，结果按该元素位宽截断。",
            "psubb" or "psubw" or "psubd" or "psubq" => "对应的整数元素相减，结果按该元素位宽截断。",
            "psadbw" => "计算对应的无符号字节差的绝对值，再按每八个元素求和。",
            "pcmpeqb" or "pcmpeqw" or "pcmpeqd" or "pcmpeqq" => "逐元素判断整数是否相等，结果写成位掩码。",
            "pcmpgtb" or "pcmpgtw" or "pcmpgtd" or "pcmpgtq" => "逐元素比较有符号整数大小，判断第一个是否较大并写入位掩码。",
            "psllw" or "pslld" or "psllq" or "psllvd" or "psllvq" => "逻辑左移打包的整数元素，低位补零。",
            "psrlw" or "psrld" or "psrlq" or "psrlvd" or "psrlvq" => "逻辑右移打包的整数元素，高位补零。",
            "psraw" or "psrad" or "psraq" or "psravd" or "psravq" => "算术右移打包的整数元素，高位填入原符号位。",
            "pslldq" => "在各 128 位半区内向左移位，移位量按字节计算。",
            "psrldq" => "在各 128 位半区内向右移位，移位量按字节计算。",
            "shufps" or "shufpd" or "pshufd" or "pshuflw" or "pshufhw" => "使用立即数从源向量选择元素并重排。",
            "permilps" or "permilpd" => "按立即数或控制向量在每个 128 位区段内选择并重排浮点元素。",
            "pshufb" => "根据控制向量逐字节选择源数据，或在对应位置填零。",
            "movmskps" or "movmskpd" or "pmovmskb" => "提取各个元素的最高位，组成整数位掩码。",
            "ptest" or "testps" or "testpd" => "按位测试向量，使用结果更新标志位。",
            "blendps" or "blendpd" or "pblendw" or "pblendd" or "blendvps" or "blendvpd" or "pblendvb" => "根据掩码在两个向量源之间选择对应元素。",
            "unpcklps" or "unpckhps" or "unpcklpd" or "unpckhpd"
                or "punpcklbw" or "punpckhbw" or "punpcklwd" or "punpckhwd" or "punpckldq" or "punpckhdq"
                or "punpcklqdq" or "punpckhqdq" => "交错合并两个向量源的低半部或高半部元素。",
            "cvtss2sd" or "cvtsd2ss" or "cvtps2pd" or "cvtpd2ps" => "在单精度和双精度浮点数之间转换。",
            "cvtsi2ss" or "cvtsi2sd" or "cvtdq2ps" or "cvtdq2pd" => "把有符号整数转换为浮点数。",
            "cvtss2si" or "cvtsd2si" or "cvtps2dq" or "cvtpd2dq" => "按当前舍入方式把浮点数转换为有符号整数。",
            "cvttss2si" or "cvttsd2si" or "cvttps2dq" or "cvttpd2dq" => "向零截断，将浮点数转换为有符号整数。",
            "pextrb" or "pextrw" or "pextrd" or "pextrq" or "extractps" => "按立即数从源向量取出一个元素。",
            "pinsrb" or "pinsrw" or "pinsrd" or "pinsrq" or "insertps" => "把选择的值插入向量的指定位置。",
            "broadcastss" or "broadcastsd" or "pbroadcastb" or "pbroadcastw" or "pbroadcastd" or "pbroadcastq" => "将一个源元素复制到向量的多个位置。",
            _ => null
        };
    }

    private static string? Condition(ConditionCode code) => code switch
    {
        ConditionCode.o => "溢出标志 OF 为 1",
        ConditionCode.no => "溢出标志 OF 为 0",
        ConditionCode.b => "CF 为 1（无符号小于）",
        ConditionCode.ae => "CF 为 0（无符号大于等于）",
        ConditionCode.e => "ZF 为 1（相等或结果为零）",
        ConditionCode.ne => "ZF 为 0（不相等或结果非零）",
        ConditionCode.be => "CF 或 ZF 为 1（无符号小于等于）",
        ConditionCode.a => "CF 和 ZF 均为 0（无符号大于）",
        ConditionCode.s => "符号标志 SF 为 1",
        ConditionCode.ns => "符号标志 SF 为 0",
        ConditionCode.p => "奇偶标志 PF 为 1",
        ConditionCode.np => "奇偶标志 PF 为 0",
        ConditionCode.l => "SF 与 OF 不同（有符号小于）",
        ConditionCode.ge => "SF 与 OF 相同（有符号大于等于）",
        ConditionCode.le => "ZF 为 1 或 SF 与 OF 不同（有符号小于等于）",
        ConditionCode.g => "ZF 为 0 且 SF 与 OF 相同（有符号大于）",
        _ => null
    };
}
