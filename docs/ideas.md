*Thinking...*

> **Evaluating initialization timing**
> 
> I’m considering the complexity of initialization timing polymorphism and weighing the implications of BeforeFieldInit versus strict .cctor along with helper type cycles. Relying on incomplete initialization feels like it might lead to nondeterministic and unsafe situations. It seems smarter to utilize a deterministic cctor dependency graph and consider the use of decoy BeforeFieldInit types. But then again, I wonder if that’s the best approach—maybe it isn’t.
> 
> **Searching for technical information**
> 
> I can definitely answer based on the PDF, but the system insists that for niche information, browsing is necessary. So, I should probably check the official repository to find the latest features and avoid duplicates. It's crucial to use primary sources for technical details, so I’ll search GitHub for the official Neo-ConfuserEx repository. Alright, time to dive into that search!
> 
> **Evaluating compatibility tiers**
> 
> I'm considering compatibility tiers, and it seems like Tier A stands out as portable and verifiable. I'm thinking about elements like MethodImpl and return-type overloads, which seem valid but may not be CLS-compliant. I should probably confirm if that's correct and what that means for compatibility overall. This area looks like it could use clearer definitions, as getting this right is crucial for ensuring the intended functionality of different implementations.

# Conclusion générale

Après analyse de l’ECMA-335 fourni, la meilleure direction pour une suite de **neo-ConfuserEx** n’est probablement pas d’ajouter encore plus de constantes chiffrées ou de branches opaques classiques. Le projet possède déjà les familles habituelles : renommage, contrôle de flux, chiffrement de constantes/ressources, proxies de références, type scrambling et protections anti-altération. ([github.com](https://github.com/NicolasBZN/neo-ConfuserEx/blob/master/README.md?utm_source=openai))

Le terrain encore largement exploitable est plutôt l’écart entre :

1. ce que la **CLI/VES exécute exactement** ;
2. ce que les métadonnées peuvent représenter ;
3. ce que C#, les décompilateurs et les analyseurs tentent de reconstruire.

Je resterais sur des transformations destinées à la **protection légitime de logiciels**, produisant du CIL valide. Je déconseille un mode basé sur des PE malformés, des métadonnées invalides ou des crashs volontaires de parseurs.

---

# Les pistes les plus prometteuses

## 1. Obfuscation par `MethodImpl` et slots virtuels

### Principe

La table `MethodImpl` et la directive `.override` permettent de dissocier :

- le nom de la méthode déclarée ;
- son slot virtuel ;
- la méthode qui fournit réellement son corps.

Une interface peut annoncer `Compute`, tandis que la classe fournit une méthode nommée aléatoirement, reliée par un `MethodImpl`.

```il
.class interface private abstract IRoute
{
    .method public abstract virtual instance int32 Compute(int32) {}
}

.class private sealed Worker
       extends [mscorlib]System.Object
       implements IRoute
{
    .method private final virtual newslot
            instance int32 x9A(int32 v)
    {
        ldarg.1
        ldc.i4 7
        xor
        ret
    }

    .override method instance int32 IRoute::Compute(int32)
      with method instance int32 Worker::x9A(int32)
}
```

### Renforcement possible

Créer plusieurs couches :

```text
appelant
  → interface covariante/contravariante
    → MethodImpl
      → slot newslot
        → méthode finale au nom aléatoire
          → véritable corps
```

On peut aussi utiliser plusieurs instanciations génériques d’une même interface et exploiter l’ordre de `InterfaceImpl`, qui participe réellement à la résolution des appels d’interface selon l’ECMA-335 §II.12.2.

### Pourquoi c’est intéressant

Un analyseur doit reconstituer simultanément :

- la hiérarchie ;
- les interfaces explicites ;
- les substitutions génériques ;
- les `MethodImpl` ;
- les slots `newslot`/`reuseslot` ;
- l’ordre des interfaces et des méthodes.

C’est nettement plus difficile qu’un proxy classique composé d’un simple `call`.

### Précautions

- Limiter cela aux classes internes ou privées.
- Éviter les API publiques et les classes utilisées par sérialisation/réflexion.
- Ne pas modifier l’ordre des interfaces sans recalculer toute la sémantique.
- Garder les méthodes corps virtuelles, comme l’exige `MethodImpl`.

**Priorité recommandée : très haute.**

---

## 2. Surcharge impossible à représenter en C#

La CLI permet des ensembles de membres que C# ne peut pas déclarer directement.

## 2.1 Surcharge uniquement par type de retour

Les signatures CLI incluent le type de retour. Il est donc possible d’avoir :

```il
.method private static int32 X(int32 a)
{
    ldarg.0
    ret
}

.method private static string X(int32 a)
{
    ldarg.0
    box [mscorlib]System.Int32
    callvirt instance string [mscorlib]System.Object::ToString()
    ret
}
```

Les appels contiennent la signature exacte :

```il
call int32 T::X(int32)
call string T::X(int32)
```

Cela est valide au niveau CTS, mais non CLS-compliant.

### Effet

Un décompilateur C# doit :

- renommer artificiellement une méthode ;
- produire du pseudo-code non compilable ;
- ou fusionner incorrectement les références.

## 2.2 Collision entre sortes de membres

Le CTS permet également qu’un type possède, sous le même nom :

- un champ ;
- une méthode ;
- une propriété ;
- un événement ;
- un type imbriqué.

Par exemple :

```text
T::State          champ
T::State()        méthode
T::State          propriété
T::State          événement
T/State           type imbriqué
```

Les tokens et signatures suffisent au runtime pour les distinguer, contrairement à de nombreux modèles de source.

### Stratégie

Créer un **namespace de collisions internes** :

- noms très courts et répétés ;
- surcharge par type de retour ;
- collision entre champs et méthodes ;
- propriétés et événements décoratifs partageant les mêmes noms.

### Précautions

- Ne pas appliquer aux membres recherchés par nom avec la réflexion.
- Exclure les contrôleurs UI, serializers, ORMs et mécanismes de binding.
- Éviter cela sur les API publiques.

**Priorité recommandée : très haute.**

---

## 3. « Coloration » des signatures avec `modopt`

Les modificateurs personnalisés font partie des signatures. Deux signatures qui diffèrent uniquement par un `modopt` ne sont pas identiques pour la CLI, même si beaucoup de langages et d’outils ignorent sa signification.

Exemple conceptuel :

```il
.class private MarkerA {}
.class private MarkerB {}

.method private static
        int32 modopt(MarkerA) F(int32 x)
{
    ldarg.0
    ret
}

.method private static
        int32 modopt(MarkerB) F(int32 x)
{
    ldarg.0
    ldc.i4.1
    add
    ret
}
```

## Utilisations possibles

### Marquage des proxies

Chaque famille de proxies reçoit un type marqueur différent :

```text
modopt(CallProxyMarker)
modopt(ConstantProxyMarker)
modopt(DispatchMarker)
```

### Multiplication des signatures internes

Deux méthodes visuellement identiques ont des signatures binaires distinctes.

### Liaison opaque

Le choix de la cible dépend du `MemberRef` exact plutôt que de ce que le décompilateur affiche comme signature source.

### Pourquoi préférer `modopt` à `modreq`

- `modopt` peut être ignoré par les outils qui ne le comprennent pas.
- `modreq` annonce au consommateur qu’il doit comprendre le modificateur.
- Un `modreq` arbitraire risque donc davantage de casser le chargement ou les outils.

### Précautions

Cette protection doit être derrière un niveau du type :

```text
Normal
Aggressive
ExperimentalSignatureWeaving
```

Certains outils peuvent normaliser ou supprimer les modificateurs au ré-enregistrement.

**Priorité recommandée : haute, mais expérimentale.**

---

## 4. Données aliasées par `FieldRVA`

La spécification autorise plusieurs champs RVA à couvrir des plages de mémoire qui se chevauchent, sous certaines conditions :

- champs statiques ;
- types valeur ;
- aucune référence managée ;
- pas de champs privés exposables par l’alias ;
- disposition adaptée.

Cela permet de stocker une seule zone de données et de la présenter sous plusieurs vues typées.

## Exemple conceptuel

```text
Blob brut de 64 octets
 ├── vue A : 16 × int32
 ├── vue B : 8 × int64
 ├── vue C : structure de clés
 └── vue D : états du dispatcher
```

Les champs peuvent pointer vers le même `DataLabel`.

## Applications

- tables de constantes ;
- clés de chiffrement ;
- tables de dispatch ;
- permutations ;
- machines à états ;
- fragments de chaînes ;
- données nécessaires aux opaque predicates.

## Renforcement

Employer plusieurs structures `ExplicitLayout` ne contenant que des entiers :

```text
struct View32 { int A, B, C, D; }
struct View64 { long X, Y; }
struct State  { ushort P0, P1, P2, P3, ...; }
```

Un même bloc est ensuite lu avec des champs RVA de types différents.

## Avantages

- Pas de routine d’initialisation évidente.
- Les valeurs ne sont pas forcément représentées comme des constantes IL.
- L’aliasing n’est pas naturellement exprimable dans du C# décompilé.
- Une analyse correcte doit relier PE, RVA, structures et accès IL.

### Précautions

- Ne jamais superposer des références objet à des entiers.
- Vérifier séparément x86 et x64.
- Éviter `cpblk` si un profil entièrement vérifiable est requis.
- Ne pas supposer l’endianness ailleurs que sur les cibles effectivement supportées.

**Priorité recommandée : très haute pour les constantes et tables.**

---

## 5. Graphe d’exceptions structurel

Le contrôle de flux classique avec un gros `switch` est aujourd’hui facilement reconnaissable. En revanche, la CLI permet de construire le graphe avec :

- `try` ;
- `catch` ;
- `filter` ;
- `fault` ;
- `finally` ;
- `leave` ;
- plusieurs clauses protégeant la même région ;
- des régions lexicalement imbriquées.

## Idée : « EH region stitching »

Découper une méthode en fragments dont les transitions empruntent différentes constructions :

```text
bloc A
  → leave vers bloc B
  → finally met à jour l’état
  → filtre sélectionne un handler
  → handler rejoint bloc C
```

Le flux principal reste normal ; les exceptions ne doivent pas nécessairement servir à chaque transition. Les régions EH servent aussi à imposer une topologie difficile à restructurer.

## Variante froide

Appliquer la protection uniquement à :

- vérifications de licence ;
- calculs rares ;
- initialisation ;
- chemins d’erreur ;
- déchiffrement à la demande.

Cela évite le coût d’exceptions fréquentes.

## Pourquoi c’est efficace

Les règles de transfert sont très différentes de celles des branches ordinaires :

- `br` ne peut pas sortir arbitrairement d’une région ;
- `leave` vide la pile ;
- `finally` est déclenché par les sorties ;
- un filtre reçoit l’exception sur sa pile ;
- le tableau EH fait partie de la sémantique.

Un décompilateur doit reconstruire un graphe structuré tout en respectant les régions protégées.

### À ne pas faire

- Exécuter une exception pour chaque bloc d’une boucle chaude.
- Produire des régions qui se chevauchent illégalement.
- Brancher au milieu d’un préfixe ou d’un handler.
- Utiliser des clauses EH volontairement invalides.

**Priorité recommandée : haute.**

---

# Autres transformations intéressantes

## 6. Proxies `ldftn`/`ldvirtftn`/`calli`

Au lieu de :

```il
call int32 T::Compute(int32)
```

générer :

```il
ldarg.0
ldftn int32 T::Compute(int32)
calli int32(int32)
```

Pour les appels virtuels :

```il
ldloc instance
dup
ldvirtftn instance int32 T::Compute(int32)
...
calli instance int32(int32)
```

Les signatures de `calli` passent par `StandAloneSig`, ce qui introduit une nouvelle couche de résolution.

### Variantes

- stocker le pointeur dans une locale typée `method ... *` ;
- choisir entre plusieurs pointeurs ;
- produire le pointeur via une méthode générique ;
- alterner delegates et `calli` ;
- reconstruire des tables internes de pointeurs de méthodes.

### Limites

- Plus fragile que les appels directs.
- Interaction à tester avec JIT, AOT et instrumentation.
- `ldvirtftn` non final est plus difficile à vérifier statiquement.

**Priorité : haute pour un mode agressif.**

---

## 7. Génériques fantômes et `constrained.`

Créer des méthodes génériques dont les paramètres servent principalement à modifier la forme des métadonnées :

```il
.method private static !!0 Transform<T,U>(!!0 value)
```

avec :

- paramètres génériques inutilisés ou partiellement utilisés ;
- contraintes de classe/interface ;
- types imbriqués génériques ;
- `MethodSpec` différents pour un même corps ;
- appels avec `constrained.` ;
- mélange contrôlé de types valeur et référence.

## Exemple de transformation

Une opération non générique :

```text
int Compute(int value)
```

devient conceptuellement :

```text
T Compute<T, TMarker>(T value)
    where T : struct
    where TMarker : IMarker
```

Le corps utilise :

- `box !0` ;
- `unbox.any !0` ;
- `constrained. !0 callvirt` ;
- `sizeof !0` ;
- des `MethodSpec` différents selon les appels.

### Avantage

La logique de résolution dépend simultanément :

- de `GenericParam` ;
- de `GenericParamConstraint` ;
- de `TypeSpec` ;
- de `MethodSpec` ;
- du comportement de `constrained.`.

### Précaution majeure

Éviter toute fermeture d’instanciation infinie et les cycles « expanding » décrits par l’ECMA-335 §II.9.2.

**Priorité : haute.**

---

## 8. Capsules d’état sous forme de types valeur

Au lieu de stocker l’état du contrôle de flux dans un simple `int32`, utiliser une structure :

```text
struct FlowState {
    ushort A;
    byte B;
    byte C;
    uint D;
}
```

Puis calculer le prochain état avec :

- `ldflda` ;
- `ldind.*` ;
- `stind.*` ;
- `ldobj`/`stobj` ;
- `sizeof` ;
- conversions tronquantes ;
- vues `ExplicitLayout`.

## Intérêt

Les décompilateurs sont très bons pour reconnaître :

```csharp
state = (state * k + c) ^ mask;
```

Ils le sont moins lorsque l’état est réparti dans un type valeur avec des accès indirects et des troncatures `byte`/`ushort`.

### Renforcement

Mélanger les écritures :

```text
stfld uint32
stind.i1
stobj State
cpobj State
```

en gardant toutefois un profil vérifiable séparé si nécessaire.

**Priorité : moyenne à haute.**

---

## 9. Arithmétique de troncature et types réduits

La pile d’évaluation transforme les petits entiers en `int32`, tandis que les stockages dans `int8` et `int16` tronquent les valeurs.

On peut construire des expressions autour de :

- `conv.i1`, `conv.u1` ;
- `conv.i2`, `conv.u2` ;
- `stloc` vers une locale courte ;
- rechargement avec extension signée ou non signée ;
- `shr` contre `shr.un` ;
- `div` contre `div.un` ;
- enums avec différents types sous-jacents.

## Exemple logique

```text
x = signExtend8((x ^ k) + c)
y = zeroExtend8(x)
```

Deux valeurs avec les mêmes huit bits bas donnent des interprétations différentes.

### Application

- encodage de constantes ;
- calcul des états ;
- sélection de branches ;
- indexation de petites tables.

Cette transformation est beaucoup plus sûre que les prédicats basés sur le temps ou l’environnement.

**Priorité : haute comme primitive complémentaire.**

---

## 10. Tableaux non vectoriels

Au lieu d’un classique `T[]`, utiliser :

- `T[,]` ;
- un tableau de rang 1 avec borne basse non nulle ;
- les méthodes synthétiques `Get`, `Set` et `Address`.

Exemple :

```il
newobj instance void int32[0...,0...]::.ctor(int32, int32)
call instance int32 int32[,]::Get(int32, int32)
call instance int32& int32[,]::Address(int32, int32)
```

## Applications

- stockage de constantes ;
- tableaux de transitions ;
- indexations transformées ;
- représentation de chaînes ;
- clés réparties sur plusieurs dimensions.

Le pseudo-code reconstruit est généralement plus lourd que pour `newarr`/`ldelem`.

### Coût

Les accès risquent d’être plus chers. À réserver aux petites tables protégées.

**Priorité : moyenne.**

---

## 11. Références typées `typedref`

Les instructions :

- `mkrefany` ;
- `refanytype` ;
- `refanyval`

permettent de transporter une adresse avec son type dynamique sans boxing classique.

## Usage possible

Cacher les transferts entre locales :

```text
locale T
 → ldloca
 → mkrefany T
 → stockage dans une locale typedref
 → refanyval T
 → ldobj T
```

L’analyseur doit suivre à la fois :

- le type statique ;
- l’adresse ;
- le `typedref` opaque ;
- le contrôle de durée de vie de la locale.

### Limites

- Fonctionnalité relativement exotique.
- Non CLS-compliant.
- À tester comme capacité optionnelle.
- Ne pas utiliser dans les champs, tableaux ou valeurs de retour.

**Priorité : expérimentale.**

---

## 12. Appels d’instance avec `this == null`

La CLI autorise qu’une méthode d’instance non virtuelle soit appelée avec un `this` nul, tant qu’elle ne le déréférence pas.

```il
ldnull
ldc.i4 123
call instance int32 Helper::Decode(int32)
```

La méthode agit alors comme une méthode statique déguisée :

```il
.method private instance int32 Decode(int32 x)
{
    // Ne jamais charger arg.0
    ldarg.1
    ldc.i4 7
    xor
    ret
}
```

## Intérêt

- Transformation non représentable naturellement en C#.
- Les analyseurs supposent souvent qu’un appel d’instance possède un objet réel.
- Permet de mélanger proxies statiques et proxies d’instance.

### Précaution

Une instrumentation ajoutant implicitement un accès à `this` casserait la méthode. Il faut exclure ces méthodes du logging, profiling interne ou injection de vérifications.

**Priorité : moyenne à haute.**

---

## 13. Labyrinthe `call`/`callvirt`/`newslot`

La CLI distingue clairement :

- appel statiquement résolu d’une méthode virtuelle avec `call` ;
- dispatch dynamique avec `callvirt` ;
- introduction d’un nouveau slot avec `newslot` ;
- réutilisation d’un slot ;
- remplacement explicite par `MethodImpl`.

On peut construire plusieurs slots ayant :

- même nom ;
- même signature ;
- différents types déclarants ;
- différentes cibles selon le type statique utilisé au call site.

## Transformation possible

Pour un corps donné :

1. base abstraite avec `M` ;
2. classe intermédiaire avec `newslot M` ;
3. classe dérivée avec un override d’un autre slot ;
4. `MethodImpl` d’interface vers l’un des slots ;
5. appels alternant `call Base::M` et `callvirt Interface::M`.

Cela produit un graphe de dispatch bien plus riche qu’un proxy de référence ordinaire.

**Priorité : très haute, notamment en combinaison avec l’idée 1.**

---

## 14. Propriétés et événements leurres

Les propriétés et événements sont essentiellement des associations de métadonnées autour de méthodes.

On peut créer :

- propriétés sans rapport évident avec les noms de leurs accesseurs ;
- méthodes `.other` ;
- propriétés indexées ;
- plusieurs propriétés regroupant des méthodes proches ;
- événements avec accesseurs réels mais nom symbolique trompeur ;
- collisions de noms avec champs et méthodes.

Les appels runtime continuent de viser les `MethodDef`, pas les lignes `Property` ou `Event`.

### Utilité

Cette protection agit surtout contre :

- la compréhension humaine ;
- les explorateurs de types ;
- la reconstruction de classes ;
- les outils qui privilégient les propriétés aux accesseurs réels.

### Limite

Ne pas appliquer aux propriétés utilisées par du binding ou de la sérialisation.

**Priorité : moyenne.**

---

## 15. Prédicats flottants basés sur NaN

Les instructions `cgt.un` et `clt.un` traitent les valeurs non ordonnées, notamment NaN, de manière particulière.

On peut créer des prédicats déterministes à partir de motifs binaires fixes :

```text
NaN cgt.un x  → vrai
NaN cgt x     → faux
```

Cela permet des formes moins classiques que :

```text
(x * 0) == 0
```

### Précaution

- Construire les valeurs via leurs motifs binaires fixes.
- Éviter de dépendre de payloads précis de NaN.
- Ne pas supposer une précision intermédiaire particulière.
- Ne pas utiliser cette technique pour des décisions fonctionnelles importantes.

**Priorité : faible à moyenne.**

---

# Combinaisons particulièrement fortes

## Combinaison A : dispatch métadonnées

```text
Interface générique
  + variance
  + ordre InterfaceImpl
  + MethodImpl
  + newslot
  + callvirt
```

C’est probablement la piste la plus différenciante pour une nouvelle génération de ConfuserEx.

## Combinaison B : signatures non exprimables

```text
Même nom
  + mêmes paramètres
  + types de retour différents
  + modopt distincts
  + collisions champ/méthode/propriété
```

Le runtime résout par token et signature exacte, tandis que le décompilateur doit produire un langage qui ne sait pas représenter la structure.

## Combinaison C : données opaques

```text
FieldRVA partagé
  + structures ExplicitLayout
  + vues int8/int16/int32/int64
  + troncatures signées/non signées
  + tables multidimensionnelles
```

Bonne base pour remplacer l’actuel chiffrement de constantes par une protection plus structurelle.

## Combinaison D : contrôle de flux hybride

```text
Dispatcher normal
  + capsules de type valeur
  + régions EH
  + appels indirects calli
  + MethodImpl pour les transitions importantes
```

Plus difficile à reconnaître qu’un unique `switch` aplati.

---

# Classement proposé

| Protection | Robustesse | Nouveauté | Coût runtime | Fragilité outils |
|---|---:|---:|---:|---:|
| `MethodImpl`/interface dispatch | Haute | Haute | Faible à moyen | Moyenne |
| Surcharge par retour | Haute | Haute | Nul | Moyenne |
| Labyrinthe de slots virtuels | Haute | Haute | Faible | Moyenne |
| Alias `FieldRVA` | Haute | Haute | Faible | Moyenne |
| Génériques + `constrained.` | Haute | Moyenne/haute | Faible à moyen | Moyenne |
| EH region stitching | Moyenne/haute | Haute | Moyen | Moyenne |
| `modopt` signatures | Moyenne | Très haute | Nul | Haute |
| `calli`/function pointers | Moyenne | Haute | Moyen | Haute |
| Capsules de types valeur | Haute | Moyenne | Faible | Faible |
| Petits entiers/troncatures | Très haute | Moyenne | Faible | Faible |
| Tableaux non vectoriels | Haute | Moyenne | Moyen | Moyenne |
| `typedref` | Faible/moyenne | Haute | Moyen | Très haute |
| `this == null` | Moyenne | Haute | Faible | Haute |
| Propriétés/événements leurres | Haute | Moyenne | Nul | Faible |
| Prédicats NaN | Moyenne | Moyenne | Faible | Moyenne |

---

# Architecture que je conseillerais

## Trois niveaux de compatibilité

### `Portable`

Uniquement :

- CIL vérifiable ;
- pas de pointeurs non managés ;
- pas de `calli` complexe ;
- pas de `typedref` ;
- pas de disposition explicite avec chevauchement ;
- pas d’hypothèse spécifique au runtime.

### `Aggressive`

Autoriser :

- `MethodImpl` complexe ;
- surcharge par retour ;
- `modopt` ;
- appels avec `this == null` ;
- fonctions indirectes ;
- RVA aliasés ;
- EH complexes.

### `Experimental`

Autoriser :

- `typedref` ;
- multi-module ;
- tableaux à bornes atypiques ;
- combinaisons de signatures exotiques ;
- CIL valide mais non vérifiable.

---

# Invariants à intégrer au moteur

Chaque protection devrait déclarer ses effets :

```text
ChangesControlFlow
ChangesStackTypes
AddsExceptionRegions
AddsVirtualSlots
ChangesInterfaceOrder
AddsGenericInstantiation
UsesUnverifiableIL
RequiresReflectionExclusion
RequiresStableMemberNames
RequiresRuntimeCapability
```

Le pipeline pourrait alors empêcher des combinaisons dangereuses.

Exemple :

```text
MethodImplWeaver
  avant Rename
  avant ReferenceProxy
  après TypeAnalysis
  incompatible avec TrimPublicMetadata
```

---

# Validation indispensable

Pour chaque méthode transformée :

1. recalculer le graphe de contrôle ;
2. recalculer l’état exact de la pile à chaque instruction ;
3. vérifier les cibles de branches et les préfixes ;
4. vérifier les frontières EH ;
5. recalculer `maxstack` ;
6. vérifier la cohérence des `MethodSpec` et `TypeSpec` ;
7. vérifier les contraintes génériques ;
8. vérifier les slots virtuels et `MethodImpl` ;
9. recharger l’assembly produit avec un second lecteur indépendant ;
10. exécuter des tests différentiels avant/après protection.

Il faut aussi vérifier les transformations après une seconde écriture de l’assembly, car certains outils normalisent :

- les `modopt` ;
- l’ordre des tables ;
- les signatures ;
- les branches courtes ;
- les corps tiny/fat ;
- les métadonnées de propriétés et événements.

---

# Roadmap réaliste

## Version 1 : protections robustes

1. **Return-Type Overload Protection**
2. **Member-Kind Collision**
3. **MethodImpl Dispatch Weaving**
4. **Virtual Slot Labyrinth**
5. **RVA Data Aliasing**
6. **Small-Integer State Encoding**

Ce lot apporte déjà une différence substantielle par rapport aux protections classiques.

## Version 2 : transformations structurelles

1. Generic Constraint Scrambler
2. `constrained.` Proxy Calls
3. EH Region Stitching
4. Value-Type State Capsules
5. Non-Vector Array Storage

## Version 3 : mode expérimental

1. `modopt` Signature Coloring
2. Function Pointer/`calli` Routing
3. Typed Reference Tunnels
4. Null-`this` Helpers
5. Multi-module/Type Forwarder Topology

---

# Mon choix si je ne devais développer que trois nouveautés

1. **MethodImpl + interfaces génériques + slots virtuels**  
   C’est la protection la plus riche sémantiquement.

2. **Surcharge par type de retour + collisions de sortes de membres**  
   Très peu coûteuse, valide, et impossible à représenter fidèlement en C#.

3. **FieldRVA aliasé + capsules `ExplicitLayout` sans références managées**  
   Excellente base pour les constantes, clés, tables de dispatch et états de contrôle.

Ces trois protections ciblent respectivement :

- la résolution des appels ;
- la reconstruction du modèle source ;
- la reconstruction des données.

Elles sont donc complémentaires, contrairement à plusieurs variantes de contrôle de flux qui attaquent toutes le même axe.