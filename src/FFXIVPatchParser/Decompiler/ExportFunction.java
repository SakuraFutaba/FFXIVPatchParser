// Export one local function and the machine instruction addresses attached to its C tokens.
// @category FFXIV
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.TreeSet;

import com.google.gson.Gson;
import ghidra.app.cmd.disassemble.DisassembleCommand;
import ghidra.app.decompiler.*;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.*;
import ghidra.program.model.listing.Function;
import ghidra.program.model.pcode.PcodeOp;
import ghidra.program.model.symbol.SourceType;

public class ExportFunction extends GhidraScript {
    private record SourceLine(String Text, TreeSet<Long> Rvas, TreeSet<Long> BlockStarts) {}

    @Override
    public void run() throws Exception {
        String[] args = getScriptArgs();
        Address base = currentProgram.getImageBase();
        Address start = base.add(Long.parseUnsignedLong(args[0], 16));
        AddressSet extent = new AddressSet();
        for (String row : Files.readAllLines(Path.of(args[1]))) {
            String[] range = row.split(" ");
            extent.add(base.add(Long.parseUnsignedLong(range[0], 16)), base.add(Long.parseUnsignedLong(range[1], 16) - 1));
        }
        for (AddressRange range : extent) {
            new DisassembleCommand(range.getMinAddress(), extent, true).applyTo(currentProgram, monitor);
        }
        Function function = getFunctionAt(start);
        if (args[2].equals("bounded")) {
            if (function == null) {
                function = currentProgram.getFunctionManager().createFunction(null, start, extent, SourceType.ANALYSIS);
            } else {
                function.setBody(extent);
            }
        } else if (function == null) {
            function = createFunction(start, null);
        }
        if (function == null) throw new IllegalStateException("Could not create a function at " + start);

        DecompInterface engine = new DecompInterface();
        try {
            if (!engine.openProgram(currentProgram)) throw new IllegalStateException(engine.getLastMessage());
            DecompileResults result = engine.decompileFunction(function, 90, monitor);
            if (!result.decompileCompleted() || result.getCCodeMarkup() == null) {
                throw new IllegalStateException(result.getErrorMessage());
            }
            List<SourceLine> lines = new ArrayList<>();
            PrettyPrinter printer = new PrettyPrinter(function, result.getCCodeMarkup(), null);
            for (ClangLine line : printer.getLines()) {
                StringBuilder text = new StringBuilder(line.getIndentString());
                TreeSet<Long> rvas = new TreeSet<>();
                TreeSet<Long> blockStarts = new TreeSet<>();
                for (ClangToken token : line.getAllTokens()) {
                    text.append(token.getText());
                    PcodeOp op = token.getPcodeOp();
                    Address address = op == null ? token.getMinAddress() : op.getSeqnum().getTarget();
                    // The decompiler can resolve jump tables before their case blocks exist in the listing.
                    if (address != null && function.getBody().contains(address)
                            && (op != null || currentProgram.getListing().getInstructionAt(address) != null)) {
                        rvas.add(address.subtract(base));
                        if (op != null && op.getParent() != null) {
                            Address block = op.getParent().getStart();
                            if (block != null && function.getBody().contains(block)) blockStarts.add(block.subtract(base));
                        }
                    }
                }
                lines.add(new SourceLine(text.toString(), rvas, blockStarts));
            }
            Files.writeString(Path.of(args[3]), new Gson().toJson(lines), StandardCharsets.UTF_8);
        }
        finally {
            engine.dispose();
        }
    }
}
