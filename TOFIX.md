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

Regression command:

```sh
dotnet run --project RevZ.csproj -- --cli /home/echo/Scaricati/sentient
```
