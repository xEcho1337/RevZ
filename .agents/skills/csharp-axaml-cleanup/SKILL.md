---
name: csharp-axaml-cleanup
description: "Apply the user's formatting style when writing, editing, reviewing, or cleaning up C# and Avalonia AXAML code. Use for requests such as 'pulisci il codice', 'sistema la formattazione', spacing around if/try blocks, or one AXAML property per line. Preserve behavior during formatting-only work."
---

# Pulizia C# e AXAML

Rendi il codice leggibile applicando queste preferenze personali. Se il compito riguarda solo la formattazione, conserva logica, nomi, valori e comportamento. Limita gli interventi ai file o alle sezioni richiesti; non avviare una riformattazione dell'intero repository per una modifica locale.

## Spaziatura C#

- Separa un `if` completo dalle istruzioni adiacenti nello stesso blocco con una sola riga vuota, sopra e sotto dove esistono altre istruzioni.
- Considera l'intera catena `if / else if / else` come una sola unità: niente righe vuote tra `}` ed `else` o `else if`.
- Applica la stessa regola all'intero gruppo `try / catch / finally`: separazione dalle istruzioni vicine, senza righe vuote tra le clausole.
- Non inserire righe vuote subito dopo `{` o subito prima di `}`. Questa eccezione riguarda **qualsiasi blocco**, inclusi cicli, rami condizionali, `try`, `catch`, `finally`, lambda, funzioni locali, costruttori e accessor; non solo l'inizio o la fine di una funzione.
- Non separare la testata di un controllo dal suo corpo. Per esempio, un `foreach` senza graffe deve rimanere adiacente all'`if` che ne costituisce il corpo.
- Espandi forme compatte come `if (condition) return;` su righe distinte. Non imporre nuove graffe alle istruzioni singole: gli esempi senza graffe sono ammessi.
- Espandi blocchi con più istruzioni o inizializzatori con più proprietà quando sono compressi su una riga. Conserva auto-property ed espressioni brevi leggibili; non espandere inutilmente `{ get; set; }`.
- Mantieni commenti associati al codice che descrivono e separa i metodi con una riga vuota. Conserva l'indentazione del progetto, normalmente quattro spazi.

### Guardia all'inizio della funzione

```csharp
private bool CanExport()
{
    if (_session is null)
        return false;

    return _session.HasChanges;
}
```

Non aggiungere una riga vuota tra la graffa iniziale e il primo `if`.

### Blocco annidato con un solo `if`

```csharp
for (var index = 0; index < File.Functions.Length; index++)
{
    if (File.Functions[index].Name == oldName)
        File.Functions[index] = File.Functions[index] with { Name = newName };
}
```

Non aggiungere righe vuote ai due estremi del corpo del ciclo. Il fatto che il ciclo sia dentro una funzione non cambia questa regola.

### `if` tra altre istruzioni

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

### Gruppo `try / catch / finally`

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

Qui serve una riga vuota prima di `try`, perché lo precede un'altra istruzione. Non serve una riga vuota dopo `finally`, perché il gruppo conclude il blocco della funzione. Se `try` fosse la prima istruzione, non servirebbe neppure la riga vuota sopra.

## AXAML

- Metti ogni attributo su una riga distinta. Il primo può restare accanto al nome dell'elemento; allinea i successivi al primo.
- Un elemento con un solo attributo può restare su una riga.
- Disponi gli elementi annidati su righe separate, con indentazione coerente.
- Conserva ordine degli attributi, namespace, binding, risorse, nomi, gestori degli eventi e valori delle proprietà.
- Non cambiare testo significativo, whitespace degli inline o contenuti con `xml:space="preserve"`.

```xml
<Button x:Name="ApplyPatchButton"
        Grid.Row="2"
        Classes="settings-action"
        Content="Apply"
        IsEnabled="False"
        Click="ApplyPatch_Click"/>
```

## Procedura e verifica

1. Parti dal contenuto attuale dei file e preserva le modifiche dell'utente. Non ripristinare vecchie copie per applicare una nuova preferenza.
2. Per trasformazioni estese preferisci strumenti che comprendono la sintassi: evita sostituzioni globali che possono confondere graffe o parole chiave nelle stringhe e nei commenti con il codice.
3. Controlla il diff. Per una modifica puramente formale, i token C# devono rimanere invariati e struttura XML e valori AXAML devono essere equivalenti. Verifica in particolare i confini dei blocchi annidati.
4. Esegui la compilazione e gli eventuali controlli esistenti proporzionati alla modifica. Non creare nuovi test solo per confermare whitespace o ripetere l'implementazione del formatter.
5. Riassumi brevemente la pulizia e la verifica. La skill non implica commit o push: segui le autorizzazioni già presenti nella conversazione.
