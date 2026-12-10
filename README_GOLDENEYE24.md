# GoldenEye24 v1

**Assistant intelligent d’analyse et de simulation crypto**  
**Protection assurée par le Bouclier Sentinelle**

GoldenEye24 est la nouvelle branche indépendante issue de Sentinelle24 V11.5.2. Elle
analyse les marchés crypto à partir de sources publiques, explique ses décisions et teste
ses stratégies uniquement avec de l’argent fictif. Aucun ordre réel, retrait, transfert,
levier ou clé privée n’est présent dans cette version.

## Ce que GoldenEye24 apporte

- ensemble explicable de cinq experts : tendance, momentum, cassure, retour à la moyenne
  et participation des volumes ;
- consensus public multi-source avec niveau A à dix sources et niveau B à cinq sources
  cohérentes, dont trois marchés directs ;
- estimation du mouvement brut et de la marge après frais avant le classement ;
- Bouclier Sentinelle : détection d’un recul au premier tick, mais rotation seulement si
  le remplaçant dépasse le bruit, le spread, les frais et le score de la position actuelle ;
- apprentissage évolutif validé sur un lot séparé : calibration, poids de l’accord des
  experts, accélération du momentum et accord des sources ;
- cours directs toutes les cinq secondes, évolution de l’heure en cours et fenêtre
  glissante de 60 minutes ;
- cinq candidats toujours visibles, toutes les cryptos analysées accessibles et fiche
  détaillée au double-clic ;
- portefeuille fictif, frais, glissement, stops, objectifs, corrélations, alertes visibles,
  journal, comparaison contrefactuelle et performances IA/humain/hybride ;
- reprise en lecture des sauvegardes Sentinelle24 V11.5.2, puis sauvegarde indépendante
  dans `%LocalAppData%\GoldenEye24` ;
- compagnon Android local strictement en lecture seule avec jeton aléatoire de 192 bits,
  absent de l’URL HTTP envoyée au serveur ;
- trading réel toujours verrouillé.
- 130 autotests hors connexion, compilation sans avertissement et contrôle visuel des
  principaux écrans.

## Résultat de recherche actuel

Sur les mêmes 1 440 bougies horaires Bitvavo et avec 0,25 % de frais plus 0,05 % de
glissement par côté, le filtre GoldenEye réduit la perte moyenne de la stratégie de
référence, mais **ne démontre pas encore un avantage rentable** :

| Actif | GoldenEye v1 | Sentinelle24 V11.5.2 | Buy & hold | Trades GoldenEye |
|---|---:|---:|---:|---:|
| BTC-EUR | -0,14 % | -1,18 % | -3,16 % | 11 |
| ETH-EUR | -1,04 % | -1,88 % | +6,95 % | 21 |
| SOL-EUR | -3,05 % | -2,99 % | +1,97 % | 27 |

La validation finale d’une variante obtient environ +0,05 %, mais sur une seule
transaction : c’est insuffisant. Le réel reste donc bloqué. GoldenEye24 ne promet pas de
rendement ni de résultat toujours positif.

## Compiler et tester

Prérequis : Windows et SDK .NET 8.

```powershell
.\VALIDER_GOLDENEYE24.ps1
```

Pour créer le dossier Windows portable :

```powershell
.\PUBLIER_GOLDENEYE24.ps1
```

L’exécutable est produit dans `publication\GoldenEye24\GoldenEye24.exe`. Cette édition
portable légère nécessite le **.NET Desktop Runtime 8** sur le PC cible.

## Données locales

GoldenEye24 lit une fois les états Sentinelle24 existants lorsqu’aucun état GoldenEye
n’existe encore. Il n’efface ni ne modifie les fichiers Sentinelle24. Les nouvelles données
sont écrites séparément dans `%LocalAppData%\GoldenEye24`.

## Règle de sécurité

La qualité d’un classement n’est pas une certitude de hausse. Toute activation future
d’argent réel devra rester dans un composant séparé, verrouillé par défaut, sans retrait ni
levier, après une validation hors échantillon et un paper trading prolongé statistiquement
significatifs.
