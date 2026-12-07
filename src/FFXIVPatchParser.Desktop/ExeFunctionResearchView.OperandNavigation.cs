using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private uint? ResolveAssemblyOperand(AssemblyRow row, DependencyObject? hit, bool explicitOperand = false)
    {
        if (!row.IsInstruction) return row.ImageRow?.PointerTargetRva;
        if (hit is not null)
        {
            var text = hit is Run { Parent: AssemblySyntaxText parent } ? parent : hit as AssemblySyntaxText;
            if (text?.Segments is { } tokens && SqPackBrowser.FindAncestor<DataGridCell>(text)?.Column == AssemblyInstructionColumn)
            {
                var point = Mouse.GetPosition(text);
                int i = 0;
                foreach (Inline inline in text.Inlines)
                {
                    if (i >= tokens.Count) break;
                    var token = tokens[i++];
                    if (inline is Run run && (hit is Run ? ReferenceEquals(run, hit) : AssemblyHoverBounds(text, run).Contains(point)))
                        return token.AddressRva ?? (explicitOperand ? null : row.Instruction.TargetRva);
                }
            }
            return explicitOperand ? null : row.Instruction.TargetRva;
        }

        // 键盘命令没有点击位置；指令内只有一个地址操作数时可直接定位。
        if (row.Instruction.TargetRva is uint direct) return direct;
        uint? target = null;
        if (row.DecimalInstruction is { } segments)
            foreach (var token in segments)
            {
                if (token.Kind == ClientInstructionTokenKind.MemoryValueLabel) break;
                if (token.AddressRva is uint address)
                {
                    if (target.HasValue && target.Value != address) return null;
                    target = address;
                }
            }
        return target;
    }

    private void OpenAssemblyOperandTarget(object sender, RoutedEventArgs e)
    {
        if (assemblyContextRow is { } row && AssemblyOperandTarget.Tag is uint address)
            NavigateAssemblyOperand(row, address);
    }
}
