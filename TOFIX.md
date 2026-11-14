# To fix

## Decompiler: undefined SSA temporaries in `sentient`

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

## Decompiler: `sw-04` call arguments and stack expressions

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
