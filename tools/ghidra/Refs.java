// Lists functions that reference each given address (image offsets in hex), with the referencing instruction.
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.*;
import ghidra.program.model.listing.*;
import ghidra.program.model.symbol.*;
import java.io.*;
public class Refs extends GhidraScript {
    @Override public void run() throws Exception {
        String[] a = getScriptArgs();
        Address base = currentProgram.getImageBase();
        try (PrintWriter w = new PrintWriter(new FileWriter(a[0], true))) {
            for (int i = 1; i < a.length; i++) {
                Address ad = base.add(Long.parseLong(a[i], 16));
                int n = 0;
                w.println("== refs to +" + a[i]);
                for (Reference r : getReferencesTo(ad)) {
                    Function f = getFunctionContaining(r.getFromAddress());
                    Instruction ins = getInstructionAt(r.getFromAddress());
                    w.println("  +" + Long.toHexString(r.getFromAddress().subtract(base)) + " in " + (f == null ? "?" : f.getName() + " +" + Long.toHexString(f.getEntryPoint().subtract(base))) + " : " + (ins == null ? "" : ins.toString()));
                    if (++n > 60) { w.println("  ..."); break; }
                }
            }
        }
    }
}
