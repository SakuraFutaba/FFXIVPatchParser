// 导出函数伪代码、指令映射以及本次构建已核对的符号和类型。
// @category FFXIV
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.List;
import java.util.TreeSet;

import com.google.gson.*;
import ghidra.program.model.data.*;
import ghidra.program.model.listing.ParameterImpl;
import ghidra.program.model.listing.Variable;
import ghidra.program.model.listing.ReturnParameterImpl;
import ghidra.app.cmd.disassemble.DisassembleCommand;
import ghidra.app.decompiler.*;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.*;
import ghidra.program.model.listing.Function;
import ghidra.program.model.pcode.PcodeOp;
import ghidra.program.model.symbol.SourceType;
import ghidra.program.model.symbol.Symbol;

public class ExportFunction extends GhidraScript {
    private record SourceLine(String Text, String AddressText, TreeSet<Long> Rvas, TreeSet<Long> BlockStarts) {}

    private record KnownSymbol(String name, String addressName) {}
    private static final Pattern importedName = Pattern.compile("FFXIVsym_[0-9A-F]{8}_[A-Za-z0-9_]+");

    private final Map<Long,String[]> symbolRows = new HashMap<>();
    private final Map<String, KnownSymbol> symbols = new HashMap<>();
    private final Map<Long,JsonObject> prototypes = new HashMap<>(), globals = new HashMap<>();
    private final Map<String,JsonObject> definitions = new HashMap<>();
    private final HashSet<Address> referenceEntries = new HashSet<>();
    private final TreeSet<Long> objectStarts = new TreeSet<>();
    private final Map<String,DataType> types = new HashMap<>();

    private static String str(JsonObject obj, String key, String fallback) {
        return obj.has(key) && !obj.get(key).isJsonNull() ? obj.get(key).getAsString() : fallback;
    }
    private static int num(JsonObject obj, String key, int fallback) {
        return Integer.parseInt(str(obj, key, Integer.toString(fallback)));
    }
    private static JsonArray entries(JsonObject obj, String key) {
        return obj.has(key) && obj.get(key).isJsonArray() ? obj.getAsJsonArray(key) : new JsonArray();
    }
    private static String typeKey(String name) {
        return name.strip().replace("::",".").replaceFirst("^FFXIVClientStructs[.]","")
            .replaceFirst("^FFXIV[.]","").replace(", ",",");
    }

    private void loadManifest(Path path) throws Exception {
        JsonObject manifest;
        try (var reader = Files.newBufferedReader(path)) { manifest = JsonParser.parseReader(reader).getAsJsonObject(); }
        var aliases = new HashMap<String,JsonObject>();
        for (var element : entries(manifest,"Types")) {
            var def = element.getAsJsonObject();
            var name = typeKey(str(def,"QualifiedName",""));
            definitions.put(name,def);
            var shortName = str(def,"Name",name);
            if (aliases.containsKey(shortName)) aliases.put(shortName,null);
            else aliases.put(shortName,def);
        }
        aliases.forEach((k,v) -> { if (v != null) definitions.putIfAbsent(k,v); });
        for (var e : entries(manifest,"Prototypes")) prototypes.put(e.getAsJsonObject().get("Rva").getAsLong(),e.getAsJsonObject());
        for (var e : entries(manifest,"Data")) globals.put(e.getAsJsonObject().get("Rva").getAsLong(),e.getAsJsonObject());
    }

    private DataType type(String raw) {
        String key = typeKey(raw.replaceAll("\\b(?:struct|class|enum|const|volatile)\\s+",""));
        if (key.endsWith("*") || key.endsWith("&")) {
            DataType target = type(key.substring(0,key.length()-1));
            return new PointerDataType(target == null ? VoidDataType.dataType : target,currentProgram.getDataTypeManager());
        }
        DataType primitive = switch (key) {
            case "void" -> VoidDataType.dataType;
            case "bool" -> BooleanDataType.dataType;
            case "char" -> CharDataType.dataType;
            case "byte","uint8_t","unsigned char","uchar","unsigned __int8" -> UnsignedCharDataType.dataType;
            case "sbyte","int8_t","signed char","__int8" -> SignedCharDataType.dataType;
            case "short","int16_t","__int16" -> ShortDataType.dataType;
            case "ushort","uint16_t","unsigned short","unsigned __int16" -> UnsignedShortDataType.dataType;
            case "int","int32_t","long int","long","__int32" -> IntegerDataType.dataType;
            case "uint","uint32_t","unsigned int","unsigned long","unsigned __int32" -> UnsignedIntegerDataType.dataType;
            case "long long","__int64","int64_t","nint" -> LongLongDataType.dataType;
            case "unsigned long long","unsigned __int64","ulong","uint64_t","size_t","nuint" -> UnsignedLongLongDataType.dataType;
            case "float" -> FloatDataType.dataType;
            case "double" -> DoubleDataType.dataType;
            default -> null;
        };
        if (primitive != null) return primitive;
        var def = definitions.get(key);
        if (def == null) return null;
        String full = typeKey(str(def,"QualifiedName",key));
        if (types.containsKey(full)) return types.get(full);
        String name = str(def,"Name",full).replaceAll("[/\\\\]","_");
        var category = new CategoryPath("/FFXIV/"+full.replace('/','_').replace('.','/'));
        var dtm = currentProgram.getDataTypeManager();
        int size = num(def,"Size",0);
        String kind = str(def,"Kind","0").toLowerCase();
        if (kind.equals("enum") || kind.equals("2")) {
            var underlying = type(str(def,"UnderlyingType","int"));
            int width = size > 0 ? size : underlying == null ? 4 : underlying.getLength();
            var en = new EnumDataType(category,name,width,dtm);
            types.put(full,en);
            for (var element : entries(def,"Values")) {
                var value = element.getAsJsonObject();
                String literal = str(value,"Value","0");
                try { en.add(str(value,"Name",""), literal.startsWith("0x") ? Long.parseUnsignedLong(literal.substring(2),16)
                    : new java.math.BigInteger(literal).longValue()); }
                catch (IllegalArgumentException | ArithmeticException ex) { printerr(full + ": " + ex.getMessage()); }
            }
            return en;
        }
        if (size == 0) {
            for (var element : entries(def,"Fields")) {
                var field = element.getAsJsonObject();
                int length = num(field,"Size",0);
                if (length > 0) size = Math.max(size,num(field,"Offset",0) + length);
            }
        }
        boolean union = kind.equals("union") || kind.equals("1");
        Composite composite = union ? new UnionDataType(category,name,dtm) : new StructureDataType(category,name,size,dtm);
        types.put(full,composite);
        for (var element : entries(def,"Fields")) {
            var field = element.getAsJsonObject();
            DataType fieldType = type(str(field,"Type",""));
            int offset = num(field,"Offset",0), count = num(field,"Count",1), length = num(field,"Size",0);
            if (fieldType == null || fieldType.getLength() <= 0 || count <= 0) continue;
            if (count > 1) fieldType = new ArrayDataType(fieldType,count,fieldType.getLength(),dtm);
            if (length > 0 && length != fieldType.getLength()) continue;
            length = fieldType.getLength();
            String fieldName = str(field,"Name",""), description = str(field,"Description",null);
            try {
                var bits = entries(field,"Bits");
                if (!bits.isEmpty() && length <= 8) {
                    var bitFields = new StructureDataType(category,name+"_"+fieldName+"_Bits",0,dtm);
                    var occupied = new java.util.BitSet(length * 8);
                    boolean representable = true;
                    for (var e : bits) {
                        var bit = e.getAsJsonObject();
                        int first = num(bit,"Offset",0), width = num(bit,"Count",1), end = first + width;
                        if (first < 0 || width <= 0 || end > length * 8 || !occupied.get(first,end).isEmpty()) {
                            representable = false;
                            break;
                        }
                        occupied.set(first,end);
                        bitFields.insertBitFieldAt(0,length,first,fieldType,width,str(bit,"Name",""),str(bit,"Description",null));
                    }
                    if (representable && bitFields.getLength() == length) {
                        var flags = new UnionDataType(category,name+"_"+fieldName,dtm);
                        flags.add(fieldType,length,"Raw",description);
                        flags.add(bitFields,length,"Bits",null);
                        if (flags.getLength() == length) fieldType = flags;
                    }
                }
                if (union) composite.add(fieldType,length,fieldName,description);
                else {
                    Structure st = (Structure)composite;
                    if (offset < 0 || (size > 0 && offset+length > size)) continue;
                    int currentSize = st.isZeroLength() ? 0 : st.getLength();
                    if (currentSize < offset+length) st.growStructure(offset+length-currentSize);
                    st.replaceAtOffset(offset,fieldType,length,fieldName,description);
                }
            } catch (InvalidDataTypeException | IllegalArgumentException ex) { printerr(full+"."+fieldName+": "+ex.getMessage()); }
        }
        return composite;
    }

    private void applyPrototype(Function f, JsonObject proto) throws Exception {
        var ret = type(str(proto,"ReturnType",""));
        if (ret == null) return;
        var params = new ArrayList<Variable>();
        for (var e : entries(proto,"Params")) {
            var param = e.getAsJsonObject();
            var dt = type(str(param,"Type",""));
            if (dt == null) return;
            params.add(new ParameterImpl(str(param,"Name",null),dt,currentProgram));
        }
        f.updateFunction(currentProgram.getCompilerSpec().getDefaultCallingConvention().getName(),new ReturnParameterImpl(ret,currentProgram),params,
            Function.FunctionUpdateType.DYNAMIC_STORAGE_ALL_PARAMS,true,SourceType.USER_DEFINED);
    }

    private void applyReference(long rva, Address base) throws Exception {
        Address addr = base.add(rva);
        var row = symbolRows.get(rva);
        var f = getFunctionAt(addr);
        if (prototypes.containsKey(rva) && f == null && currentProgram.getMemory().contains(addr)) {
            if (currentProgram.getFunctionManager().getFunctionContaining(addr) == null) {
                f = currentProgram.getFunctionManager().createFunction(null,addr,new AddressSet(addr),SourceType.ANALYSIS);
                referenceEntries.add(addr);
            }
        }
        if (row != null) {
            String label = "FFXIVsym_" + row[0] + "_" + row[2].replaceAll("[^A-Za-z0-9_]","_");
            if (f != null) f.setName(label,SourceType.USER_DEFINED);
            else currentProgram.getSymbolTable().createLabel(addr,label,SourceType.USER_DEFINED).setPrimary();
            symbols.put(label,new KnownSymbol(row[2].replace(".","::"),(row[1].equals("F")?"FUN_":"DAT_")+Long.toHexString(addr.getOffset())));
        }
        if (f != null && prototypes.containsKey(rva)) applyPrototype(f,prototypes.get(rva));
        if (globals.containsKey(rva) && getInstructionAt(addr) == null) {
            var dt = type(str(globals.get(rva),"Type",""));
            if (dt == null || dt.getLength() < 1) return;
            var next = objectStarts.higher(rva);
            if (next != null && next-rva < dt.getLength()) return;
            var end = addr.add(dt.getLength()-1);
            var block = currentProgram.getMemory().getBlock(addr);
            if (block == null || block.isExecute() || !block.contains(end)) return;
            if (currentProgram.getListing().isUndefined(addr,end)) createData(addr,dt);
        }
    }

    @Override
    public void run() throws Exception {
        String[] args = getScriptArgs();
        Address base = currentProgram.getImageBase();
        if (args.length > 6 && Files.isRegularFile(Path.of(args[6]))) loadManifest(Path.of(args[6]));
        for (String line : Files.readAllLines(Path.of(args[4]),StandardCharsets.UTF_8)) {
            String[] parts = line.split("\\t",3);
            if (parts.length == 3) symbolRows.put(Long.parseUnsignedLong(parts[0],16),parts);
        }
        objectStarts.addAll(globals.keySet());
        objectStarts.addAll(symbolRows.keySet());
        var engine = new DecompInterface();
        try {
            if (!engine.openProgram(currentProgram)) throw new IllegalStateException(engine.getLastMessage());
            if (args[0].equals("batch")) {
                var out = Path.of(args[3]);
                Files.createDirectories(out);
                try (var reader = Files.newBufferedReader(Path.of(args[1]))) {
                    for (var element : JsonParser.parseReader(reader).getAsJsonArray()) {
                        monitor.checkCancelled();
                        var task = element.getAsJsonObject();
                        long rva = task.get("Rva").getAsLong();
                        var output = out.resolve(String.format("%08X.json",rva));
                        Files.deleteIfExists(output);
                        try {
                            AddressSet extent = new AddressSet();
                            for (var e : entries(task,"Ranges")) {
                                var range = e.getAsJsonObject();
                                extent.add(base.add(range.get("Start").getAsLong()),base.add(range.get("End").getAsLong()-1));
                            }
                            var targets = new HashSet<Long>();
                            for (var e : entries(task,"Targets")) targets.add(e.getAsLong());
                            export(base,base.add(rva),extent,task.get("Bounded").getAsBoolean(),targets,engine,output);
                        } catch (Exception ex) {
                            monitor.checkCancelled();
                            printerr("Export failed at "+Long.toHexString(rva)+": "+ex);
                        }
                    }
                }
            } else {
                AddressSet extent = new AddressSet();
                for (String row : Files.readAllLines(Path.of(args[1]))) {
                    String[] range = row.split(" ");
                    extent.add(base.add(Long.parseUnsignedLong(range[0],16)),base.add(Long.parseUnsignedLong(range[1],16)-1));
                }
                var targets = new HashSet<Long>();
                for (String rva : Files.readAllLines(Path.of(args[5]))) targets.add(Long.parseUnsignedLong(rva,16));
                export(base,base.add(Long.parseUnsignedLong(args[0],16)),extent,args[2].equals("bounded"),targets,engine,Path.of(args[3]));
            }
        } finally { engine.dispose(); }
    }

    private void export(Address base, Address start, AddressSet extent, boolean bounded, HashSet<Long> targets,
                        DecompInterface engine, Path output) throws Exception {
        for (AddressRange range : extent) {
            new DisassembleCommand(range.getMinAddress(), extent, true).applyTo(currentProgram, monitor);
        }
        Function function = getFunctionAt(start);
        if (referenceEntries.remove(start) && !bounded && function != null) {
            currentProgram.getFunctionManager().removeFunction(start);
            function = null;
        }
        if (bounded) {
            var manager = currentProgram.getFunctionManager();
            var conflicts = new ArrayList<Function>();
            var overlap = manager.getFunctionsOverlapping(extent);
            while (overlap.hasNext()) {
                var candidate = overlap.next();
                if (!candidate.getEntryPoint().equals(start)) conflicts.add(candidate);
            }
            for (var other : conflicts) {
                var remainder = other.getBody().subtract(extent);
                if (remainder.contains(other.getEntryPoint())) other.setBody(remainder);
                else manager.removeFunction(other.getEntryPoint());
            }
            if (function == null) {
                function = currentProgram.getFunctionManager().createFunction(null, start, extent, SourceType.ANALYSIS);
            } else {
                function.setBody(extent);
            }
        } else if (function == null) {
            function = createFunction(start, null);
        }
        if (function == null) throw new IllegalStateException("Could not create a function at " + start);

        targets.add(start.subtract(base));
        var instructions = currentProgram.getListing().getInstructions(function.getBody(),true);
        while (instructions.hasNext()) {
            for (var ref : instructions.next().getReferencesFrom()) {
                Address target = ref.getToAddress();
                if (target.getAddressSpace().equals(base.getAddressSpace())) targets.add(target.subtract(base));
            }
        }
        for (long rva : targets) {
            try { applyReference(rva,base); }
            catch (Exception ex) { monitor.checkCancelled(); printerr("Symbol at "+Long.toHexString(rva)+": "+ex); }
        }
        engine.flushCache();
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
            String raw = text.toString();
            var matcher = importedName.matcher(raw);
            String readable = matcher.replaceAll(m -> Matcher.quoteReplacement(symbols.containsKey(m.group())
                ? symbols.get(m.group()).name() : m.group()));
            String addressText = readable.equals(raw) ? null : matcher.reset().replaceAll(m -> Matcher.quoteReplacement(
                symbols.containsKey(m.group()) ? symbols.get(m.group()).addressName() : m.group()));
            lines.add(new SourceLine(readable, addressText, rvas, blockStarts));
        }
        if (lines.stream().allMatch(line -> line.Rvas().isEmpty())) {
            // Shared implementations can have token addresses outside this entry's body.
            lines.stream().filter(line -> {
                String source = line.Text().stripLeading();
                return !source.isBlank() && !source.startsWith("/*") && !source.startsWith("//");
            }).findFirst().ifPresent(line -> line.Rvas().add(start.subtract(base)));
        }
        Files.writeString(output,new Gson().toJson(lines),StandardCharsets.UTF_8);
    }
}
