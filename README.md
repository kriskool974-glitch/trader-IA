# Trader IA

Appli PC (Windows, C# .NET 8 WinForms) de trading assisté par agents IA sur Coinbase.
Base : GoldenEye24 (suite de Sentinelle24), avec les idées d'IrisGarde24 et du radar XTrend.

- **Argent fictif par défaut.** Le branchement Coinbase réel est codé mais verrouillé
  (barrière `LiveExecutionGate`) : il ne s'ouvre que sur décision explicite de l'utilisateur,
  et seulement si le bulletin des agents remplit ses 7 critères. Depuis la 2.6, ce bulletin est calculé
  sur un compte « miroir du réel » : achats seulement, 100 € par achat, frais du comptant 1,3 % l'aller-retour,
  au moins 100 achats sur 30 jours et un gain moyen net ≥ +0,3 % par achat (audit du 11/12/2026, docs/AUDIT.md).
- **Multi-IA (2.9.21).** L'agent analyste peut utiliser, au choix dans Paramètres : Google Gemini (gratuit),
  Mistral AI (gratuit possible), Groq (gratuit), OpenRouter (modèles gratuits), ChatGPT/OpenAI, DeepSeek ou Claude.
  Une seule IA active à la fois ; la clé est testée sans consommer d'avis, chiffrée par Windows (DPAPI) et n'est envoyée
  que dans l'en-tête d'autorisation. Conseil seulement : l'analyste ne passe aucun ordre.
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
