---
name: csharp-axaml-cleanup
description: "Apply the user's formatting style when writing, editing, reviewing, or cleaning up C# and Avalonia AXAML code. Use for requests such as 'clean up the code', 'fix the formatting', spacing around if/try blocks, or one AXAML property per line. Preserve behavior during formatting-only work."
---

# C# and AXAML Cleanup

Make code readable by applying these personal preferences. For formatting-only tasks, preserve logic, names, values, and behavior. Limit changes to the requested files or sections; do not reformat the entire repository for a local change.

## C# Spacing

- Separate a complete `if` from adjacent statements in the same block with a single blank line above and below where other statements exist.
- Treat the entire `if / else if / else` chain as one unit: no blank lines between `}` and `else` or `else if`.
- Apply the same rule to the entire `try / catch / finally` group: separate it from neighboring statements, with no blank lines between clauses.
- Do not insert blank lines immediately after `{` or immediately before `}`. This exception applies to **any block**, including loops, conditional branches, `try`, `catch`, `finally`, lambdas, local functions, constructors, and accessors; not just the beginning or end of a function.
- Do not separate a control statement's header from its body. For example, a `foreach` without braces must remain adjacent to the `if` that forms its body.
- Expand compact forms such as `if (condition) return;` onto separate lines. Do not require new braces for single statements: examples without braces are allowed.
- Expand blocks with multiple statements or initializers with multiple properties when compressed onto one line. Keep auto-properties and short, readable expressions; do not unnecessarily expand `{ get; set; }`.
- Keep comments associated with the code they describe and separate methods with a blank line. Preserve the project's indentation, normally four spaces.

### Guard at the Beginning of a Function

```csharp
private bool CanExport()
{
    if (_session is null)
        return false;

    return _session.HasChanges;
}
```

Do not add a blank line between the opening brace and the first `if`.

### Nested Block with a Single `if`

```csharp
for (var index = 0; index < File.Functions.Length; index++)
{
    if (File.Functions[index].Name == oldName)
        File.Functions[index] = File.Functions[index] with { Name = newName };
}
```

Do not add blank lines at either end of the loop body. This rule still applies when the loop is inside a function.

### `if` Between Other Statements

```csharp
UpdateState();

if (hasChanges)
{
    ApplyChanges();
}
else
{
    KeepCurrentState();
}

RefreshView();
```

### `try / catch / finally` Group

```csharp
private async Task ExportAsync()
{
    PrepareExport();

    try
    {
        if (_session is null)
            return;

        await WriteAsync();
    }
    catch (IOException exception)
    {
        ReportError(exception);
    }
    finally
    {
        ResetExportState();
    }
}
```

A blank line is needed before `try` here because another statement precedes it. No blank line is needed after `finally` because the group ends the function block. If `try` were the first statement, no blank line would be needed above it either.

## AXAML

- Put each attribute on a separate line. The first may remain next to the element name; align subsequent attributes with the first.
- An element with a single attribute may remain on one line.
- Place nested elements on separate lines, with consistent indentation.
- Preserve attribute order, namespaces, bindings, resources, names, event handlers, and property values.
- Do not change meaningful text, inline whitespace, or content with `xml:space="preserve"`.

```xml
<Button x:Name="ApplyPatchButton"
        Grid.Row="2"
        Classes="settings-action"
        Content="Apply"
        IsEnabled="False"
        Click="ApplyPatch_Click"/>
```

## Procedure and Verification

1. Start from the current file contents and preserve the user's changes. Do not restore old copies to apply a new preference.
2. For extensive transformations, prefer syntax-aware tools: avoid global replacements that may confuse braces or keywords in strings and comments with code.
3. Review the diff. For a formatting-only change, C# tokens must remain unchanged, and XML structure and AXAML values must remain equivalent. Pay particular attention to nested block boundaries.
4. Run the build and any existing checks appropriate to the change. Do not create new tests solely to confirm whitespace or duplicate the formatter's implementation.
5. Briefly summarize the cleanup and verification. The skill does not imply a commit or push: follow the authorization already provided in the conversation.
