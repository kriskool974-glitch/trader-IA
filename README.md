# Trader AI V2 multi AI

(anciennement « Trader IA » : l'exécutable reste `TraderIA.exe` et les données restent dans
`%LOCALAPPDATA%\TraderIA`, rien n'est perdu à la mise à jour.)

Appli PC (Windows, C# .NET 8 WinForms) de trading assisté par agents IA sur Coinbase.
Base : GoldenEye24 (suite de Sentinelle24), avec les idées d'IrisGarde24 et du radar XTrend.

- **Argent fictif par défaut.** Le branchement Coinbase réel est codé mais verrouillé
  (barrière `LiveExecutionGate`) : il ne s'ouvre que sur décision explicite de l'utilisateur,
  et seulement si le bulletin des agents remplit ses 7 critères. Depuis la 2.6, ce bulletin est calculé
  sur un compte « miroir du réel » : achats seulement, 100 € par achat, frais du comptant 1,3 % l'aller-retour,
  au moins 100 achats sur 30 jours et un gain moyen net ≥ +0,3 % par achat (audit du 11/12/2026, docs/AUDIT.md).
- Aucune clé API dans ce dépôt. Ne jamais y ajouter de fichier `.pem`, `config.yaml` ou `.env`.

## Nouveau dans la V2 : le conseil multi-IA (gratuit)

Au lieu d'un seul « agent analyste IA », plusieurs IA lisent le même marché (prix, actualité, avis des agents),
donnent chacune leur avis, puis votent. Le conseil ne compte que pour **une seule voix** parmi les agents :
il conseille, il ne passe aucun ordre. Argent fictif, trading réel toujours verrouillé.

- Il faut au moins **2 IA d'accord** (ou 1 si une seule IA est active) pour que le conseil dise « achat » ou « vente ».
- Si une IA dit achat et une autre vente : **désaccord signalé**, le conseil dit « attendre ».
- Chaque IA a sa propre limite d'avis par jour ; si son quota gratuit est atteint, elle se met en pause sans bloquer les autres.
- Dans le **Mode rapide**, l'encart « Conseil multi-IA » montre le verdict, l'accord (x/y IA) et une ligne par IA
  (avis, confiance, résumé, risque, ou son état : en pause quota, Ollama éteint…).

### Régler les IA

Paramètres → onglet **« Conseil multi-IA »** : une ligne par IA. Colle la clé, clique **Tester**
(la clé est vérifiée sans consommer d'avis, la liste des modèles se remplit), puis l'IA s'active.
Chaque clé est chiffrée par Windows (DPAPI) dans son propre fichier `ia-<fournisseur>.key`, jamais affichée
ni écrite dans le journal. Le réglage et l'usage du jour sont dans `conseil-ia-v2.json`.
Ton ancien réglage (`analyste-v1.json` + `analyste.key`) est repris automatiquement au premier lancement.

| IA | Prix | Où obtenir la clé |
|---|---|---|
| Google Gemini | gratuit (≈ 20 avis/jour) | https://aistudio.google.com/apikey → « Créer une clé API » (commence par `AIza`) |
| Mistral AI | gratuit (offre « Experiment ») | https://console.mistral.ai/api-keys → « Create new key » |
| Groq | gratuit (quotas par jour) | https://console.groq.com/keys → « Create API Key » (commence par `gsk_`) |
| OpenRouter | gratuit (modèles « :free », environ 50 avis par jour) | https://openrouter.ai/keys → « Create Key » (commence par `sk-or-`) ; l'appli n'utilise que les modèles gratuits |
| Ollama (IA locale) | gratuit, sans compte ni clé | voir ci-dessous |
| Claude (Anthropic) | **payant**, facultatif | https://console.anthropic.com/ |

### Installer Ollama (IA qui tourne sur ton PC)

1. Télécharge et installe Ollama : https://ollama.com/download
2. Ouvre un terminal (PowerShell) et télécharge un modèle : `ollama pull llama3.1:8b`
   (autres choix légers : `qwen2.5:7b`, `mistral:7b` ; il faut environ 8 Go de mémoire).
3. Laisse Ollama lancé. Dans Paramètres, ligne Ollama : adresse `http://localhost:11434/`, clique **Tester** :
   les modèles installés apparaissent. Si Ollama n'est pas lancé, l'appli l'indique clairement.

Rien ne sort du PC avec Ollama. Par sécurité, seule une adresse locale (localhost) est acceptée.

## Lancer l'appli depuis le Bureau (Windows)

Une seule fois : clic droit sur `CREER_RACCOURCI_BUREAU.ps1` → « Exécuter avec PowerShell ».
Le raccourci « Trader AI V2 multi AI » apparaît sur le Bureau. Il lance `LANCER_TRADER_AI.bat`, qui récupère
la dernière version de la branche `claude/v2-multi-ia` (si Internet est là), compile, puis ouvre l'appli.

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

Recherche : `docs/LABO.md`, `docs/AGENTS_BANC.md` et, pour la V2, `docs/V2_STRATEGIES.md`
(validation walk-forward ancrée hors échantillon, `Core/WalkForwardLab.cs`, commande `--v2` du ResearchRunner).
