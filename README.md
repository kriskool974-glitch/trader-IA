# Trader IA

Appli PC (Windows, C# .NET 8 WinForms) de trading assisté par agents IA sur Coinbase.
Base : GoldenEye24 (suite de Sentinelle24), avec les idées d'IrisGarde24 et du radar XTrend.

- **Argent fictif par défaut.** Le branchement Coinbase réel est codé mais verrouillé
  (barrière `LiveExecutionGate`) : il ne s'ouvre que sur décision explicite de l'utilisateur,
  et seulement si le bulletin des agents remplit ses 6 critères.
- Aucune clé API dans ce dépôt. Ne jamais y ajouter de fichier `.pem`, `config.yaml` ou `.env`.

## Compiler et tester (Windows)

```powershell
powershell -ExecutionPolicy Bypass -File .\VALIDER_GOLDENEYE24.ps1
```

Le script compile hors ligne et lance les autotests (`src/Sentinelle24.SelfTest`).
L'exécutable est produit dans `src/Sentinelle24.App/bin/Release/net8.0-windows/GoldenEye24.exe`.

## Structure

- `src/Sentinelle24.Core` : moteur (prévisions, consensus multi-source, agents IA, risques, backtest, Coinbase).
- `src/Sentinelle24.App` : interface (Marchés, Mode rapide, Moniteur IA, Comptes, ticket d'ordre SL/TP).
- `src/Sentinelle24.SelfTest` : autotests.
