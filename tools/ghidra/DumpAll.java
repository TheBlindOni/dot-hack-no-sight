// Decompiles every function into <out>, each headed "// ===== name @ +offset".
import ghidra.app.script.GhidraScript;
import ghidra.app.decompiler.*;
import ghidra.program.model.listing.*;
import ghidra.program.model.address.*;
import java.io.*;
public class DumpAll extends GhidraScript {
    @Override public void run() throws Exception {
        String[] a = getScriptArgs();
        DecompInterface d = new DecompInterface();
        d.openProgram(currentProgram);
        Address base = currentProgram.getImageBase();
        int n = 0;
        try (PrintWriter w = new PrintWriter(new BufferedWriter(new FileWriter(a[0])))) {
            for (Function f : currentProgram.getFunctionManager().getFunctions(true)) {
                DecompileResults r = d.decompileFunction(f, 30, monitor);
                w.println("// ===== " + f.getName() + " @ +" + Long.toHexString(f.getEntryPoint().subtract(base)));
                w.println(r.decompileCompleted() ? r.getDecompiledFunction().getC() : "// failed");
                if (++n % 2000 == 0) { w.flush(); println("done " + n); }
            }
        }
        println("total " + n);
    }
}
