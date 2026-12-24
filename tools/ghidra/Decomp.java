// Decompiles functions at the given addresses (image offsets in hex) into one text file.
// Usage: -postScript Decomp.java <outfile> <rva> [<rva> ...]
import ghidra.app.script.GhidraScript;
import ghidra.app.decompiler.*;
import ghidra.program.model.listing.*;
import ghidra.program.model.address.*;
import java.io.*;
public class Decomp extends GhidraScript {
    @Override public void run() throws Exception {
        String[] a = getScriptArgs();
        DecompInterface d = new DecompInterface();
        d.openProgram(currentProgram);
        Address base = currentProgram.getImageBase();
        try (PrintWriter w = new PrintWriter(new FileWriter(a[0], true))) {
            for (int i = 1; i < a.length; i++) {
                Address ad = base.add(Long.parseLong(a[i], 16));
                Function f = getFunctionContaining(ad);
                if (f == null) { f = createFunction(ad, null); }
                if (f == null) { w.println("// no function at " + a[i]); continue; }
                DecompileResults r = d.decompileFunction(f, 120, monitor);
                w.println("// ===== " + f.getName() + " @ +" + Long.toHexString(f.getEntryPoint().subtract(base)) + " (asked " + a[i] + ")");
                w.println(r.decompileCompleted() ? r.getDecompiledFunction().getC() : "// failed: " + r.getErrorMessage());
            }
        }
    }
}
