# Corpus Samples

Mini-applications .NET Framework utilisées pour comparer le comportement avant et après
protection par ConfuserEx.

## Règles de déterminisme

Chaque programme est **déterministe** : pour une version compilée donnée, il produit
toujours la même sortie standard et le même code de retour.

Sont exclus :
- `DateTime.Now`, `Guid.NewGuid`, `Random` sans graine
- accès réseau, fichiers externes, saisie utilisateur
- toute source d'entropie non maîtrisée

Le formatage numérique utilise `CultureInfo.InvariantCulture`.

## Compilation

Les projets sont SDK-style (`net461`) et inclus dans `Confuser2.sln` sous le dossier de solution
`Samples`.

```powershell
# Depuis la racine du dépôt
dotnet build .\UnitTest\Samples\BasicFlow\BasicFlow.csproj -c Release
dotnet build .\UnitTest\Samples\ExceptionFlow\ExceptionFlow.csproj -c Release
dotnet build .\UnitTest\Samples\Constants\Constants.csproj -c Release
dotnet build .\UnitTest\Samples\KoiVmSample\KoiVmSample.csproj -c Release
```

Les binaires Release sont produits dans le dossier `bin\Release\` de chaque projet.

## Exécution

```powershell
# Depuis src/ConfuserEx/
.\UnitTest\Samples\BasicFlow\bin\Release\BasicFlow.exe
.\UnitTest\Samples\ExceptionFlow\bin\Release\ExceptionFlow.exe
.\UnitTest\Samples\Constants\bin\Release\Constants.exe
```

## Échantillons

### BasicFlow

| Propriété       | Valeur                                  |
|-----------------|-----------------------------------------|
| Sortie attendue | `RESULT:PASS`                           |
| Code de sortie  | `0`                                     |
| Couverture      | if/else, switch, for, while, récursion  |

### ExceptionFlow

| Propriété       | Valeur                                                         |
|-----------------|----------------------------------------------------------------|
| Sortie attendue | `RESULT:PASS`                                                  |
| Code de sortie  | `0`                                                            |
| Couverture      | try/catch, try/finally, DivideByZeroException, exception perso |

### Constants

| Propriété       | Valeur                                                                       |
|-----------------|------------------------------------------------------------------------------|
| Sortie attendue | `RESULT:PASS`                                                                |
| Code de sortie  | `0`                                                                          |
| Couverture      | chaînes (vide, ASCII, Unicode, répétées), int Min/Max, long Min/Max,        |
|                 | float NaN, double ±Infinity, −0.0 vs +0.0, formatage InvariantCulture       |

## Protection matrix samples (SDK-style, multi-target)

Les projets `MatrixCli`, `MatrixLib`, `MatrixLibHost` et `MatrixWpf` (plus `Shared\MatrixLogic.cs`)
sont utilisés par `UnitTest\ProtectionMatrix` pour vérifier les protections sur toute la famille
.NET Framework (`net20`, `net35`, `net40`, `net45`, `net451`, `net452`, `net46`, `net461`, `net462`,
`net47`, `net471`, `net472`, `net48`, `net481`) et .NET moderne (`net8.0`, `net10.0`) pour les
applications console, bibliothèques (DLL) et WPF (WPF à partir de `net40`).

Chaque échantillon est déterministe et lit la ressource embarquée `matrix-resource.txt` (pour tester
la protection `resources`). Voir [BUILDING.md](../../BUILDING.md#protection-matrix-tests) pour
l'exécution de la matrice.
