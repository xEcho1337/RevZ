# To fix

## Risolti

### Decompiler: undefined SSA temporaries in `sentient`

The original undefined temporaries (`x10`, `x15`, `x1257`, and similar) no
longer leak into the generated source. Constant x86 operations used by the
sample are modeled well enough for the optimizer to remove the dead paths and
the surviving AST contains declared values only. This includes constant
`mul`, `div`, `seto`, `cmov`, `shld`, `cmpxchg`, `sbb`, partial-register
aliases, and the corresponding CFG/phi cleanup.

The remaining `sentient` issue is separate: the binary deliberately uses
undefined CPU behavior (`ROR` overflow and `BSF` destination values), and the
Ryzen profile still needs to be validated against the real execution path.

### Decompiler: `sw-04` call arguments and stack expressions

External call arguments and return types are recovered using the SysV AMD64
calling convention. `memset`, `printf`, `fgets`, `strlen`, `strcmp`, and `puts`
now receive their arguments, and `strcmp` is represented as an integer result.
Stack addresses are emitted from the buffer base with an indexed access, and
the stack-canary load/compare is preserved.

The current output is equivalent to:

```c
memset(&stack_0x110, 0x0, 0x100);
while (1) {
    printf("🚩 Qual'è la flag? : ");
    fgets(&stack_0x110, 0x100, *0x4060);
    stack_0x118 = strlen(&stack_0x110);
    if (stack_0x118 != 0x0) {
        if ((stack_0x110[stack_0x118 - 0x1] & 0xFF) == '\n')
            stack_0x110[stack_0x118 - 0x1] = 0x0;
        int call5 = strcmp(&stack_0x110, "flag{0cca06f6}");
        if (call5 == 0x0) break;
    }
    puts("❌ Sbagliato! Prova ancora");
}
```

### CLI e analisi ELF

The CLI can print the disassembly alongside the decompilation, detects an ELF
entry point when symbols are unavailable, and discovers functions beginning at
`endbr64`. Opening a binary also focuses the entry function in both views.

## Ancora da risolvere

### `sentient`: path dipendente dalla CPU

The current decompilation of `/home/echo/Scaricati/sentient` emits the
`"instead of using the hexrays..."` path, while the Ryzen run reported by the
author reaches `"this is my really amazing software..."`. The `cmovne` at
`0x4010f4` has a subtle but defined 64-bit-mode rule: when its destination is
32-bit (`eax`) and the condition is false, the upper 32 bits of `rax` are
still cleared. RevZ now models this correctly, so `shr rax, 32` becomes `0`
and the main `sentient` path reaches the expected message. The later
`ROR`/`SETO` sequence is separately undefined and must remain
profile-dependent; `sentient (1)` still needs a clean regression check after
this correction.

Regression inputs: `sentient` and `sentient (1)`.

Regression command:

```sh
dotnet run --project RevZ.csproj -- --cli /home/echo/Scaricati/sentient
```

## Storico dettagliato

The following notes describe the original failures and are kept as context.

### Original `sentient` SSA failure

The current decompilation of `/home/echo/Scaricati/sentient` emits many undefined temporaries such as `x10`, `x15`, `x1257`, and `x2394`:

```c
if (x10 != 0x1) {
    *(stack_0x80 + 0x1) = x1257 + 0x96;
}
```

These values are not declared in the generated function. They are intermediate SSA values left behind when the IR builder or optimizer cannot connect register aliases, constant propagation, and the surviving basic blocks. The issue is especially visible after control-flow simplification removes opaque-predicate branches, leaving arithmetic instructions from unreachable paths or unresolved register values in the AST.

Investigate the complete pipeline:

- model the remaining constant x86 operations used by this sample (`mul`, `div`, `seto`, `cmov`, `shld`, and related flag producers) so constant branches can be folded safely;
- preserve correct partial-register semantics when writing and reading `rax`/`eax`/`al` and the other aliases;
- make dead-code elimination remove instructions whose results are no longer reachable or used;
- ensure AST generation declares every surviving temporary, or suppresses pure intermediate values that have no valid definition;
- verify predecessor/phi metadata after unreachable blocks are removed.

### Original `sw-04` call failure

The decompilation of `sw-04` loses the SysV AMD64 arguments for every external
call. The AST emits calls such as `memset()`, `printf()`, `fgets()`, `strlen()`,
`strcmp()`, and `puts()` without arguments even though the disassembly places
their arguments in `RDI`, `RSI`, and `RDX` before each call. The call resolver and
AST emitter must preserve those values and use the correct signatures and return
types. In particular, `strcmp` returns an integer and its result is tested
against zero; it must not become an `_unknown64` value masked with
`0xFFFFFFFF`.

The stack buffer is also reconstructed incorrectly. The output introduces
temporary pointer aliases such as `mem6`, `mem7`, and `mem8`, emits
`rsp + *mem7 - 0x1 - 0x110`, and treats `stack_0x110` as both a scalar and an
array. The address calculation should be expressed from the buffer base at
`[rbp - 0x110]`, with the `strlen` result used as an index, so the newline
removal becomes the equivalent of `buffer[length - 1] = 0`.

The `fs:[0x28]` load and final comparison are a stack-canary sequence. It should
be recognized as a canary value saved at `[rbp - 0x8]`, compared with the value
reloaded from `fs:[0x28]`, and routed to `__stack_chk_fail` only on mismatch.

Regression input: the `sw-04` binary. Relevant calls are at `0x11EC` through
`0x12E6`; the expected control flow asks for a flag, strips the trailing
newline, compares the buffer with `"flag{0cca06f6}"`, and prints either the
success or failure message.

Regression command:

```sh
dotnet run --project RevZ.csproj -- --cli /home/echo/Scaricati/sentient
```
