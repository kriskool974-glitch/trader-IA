# Banc d'essai des agents (12/12/2026)

Commande : `dotnet run -c Release --project src\Sentinelle24.ResearchRunner -- --agents <dossier> BTC-EUR ETH-EUR SOL-EUR XRP-EUR ADA-EUR LINK-EUR`
(code : `Core/AgentLab.cs`). 2 ans de bougies 1 h Yahoo (déc. 2024 → déc. 2026), 6 cryptos.
Chaque agent donne son avis à chaque heure avec seulement le passé. Deux mesures :
- **avance** : ce que le prix fait 24 h après son avis, comparé à une heure prise au hasard (avant frais) ;
- **le suivre seul** : entrée sur « achat », sortie sur « vente », frais du comptant (0,60 % + 0,60 % + glissement).

| Agent | Avance moyenne après un achat (24 h) | Le suivre en achat seul | Achat + vente |
|---|---|---|---|
| Tendance (EMA 9/26) | ≈ 0,00 % | perd sur 6/6 (≈ −99 %, ~290 trades) | perd 6/6 |
| Oscillateurs (RSI) | +0,07 % | perd 6/6 (≈ −88 %) | perd 6/6 |
| Cassure | +0,09 % | perd 6/6 (≈ −90 %) | perd 6/6 |
| Moniteur (mouvements brutaux) | +0,06 % | perd 6/6 (≈ −99 %, ~570 trades) | perd 6/6 |
| Marché global | +0,01 % | perd 6/6 (−100 %, ~650 trades) | perd 6/6 |
| Consensus (sans analyse : variation 24 h) | +0,01 % | perd 6/6 (≈ −87 %) | perd 6/6 |
| **Tendance de fond (journalier)** | +0,06 % achat, +0,12 % vente | gagne 1/6 (ETH +35 %), ≈ −11 % en moyenne, ~8 trades | **gagne 5/6, +56 % en moyenne** (perd sur XRP) |

Non testables (pas d'historique) : carnet d'ordres, actualité, analyste IA, consensus complet (le moteur de
prévision complet a déjà été testé au labo : il perd ~10 %).

## Conclusion

- L'avance des agents rapides est de l'ordre de 0,01 à 0,1 % par avis, alors qu'un aller-retour coûte 1,3 % :
  **aucun agent rapide ne couvre les frais**. Plus ils changent d'avis souvent, plus ils perdent.
- Seule la tendance de fond a un vrai effet, surtout en **vente** pendant les baisses : en achat seul (le réel au
  comptant), elle ne gagne pas non plus de façon fiable.
- Limite : les agents tournent ici sur des bougies d'une heure ; dans l'appli ils voient des cours plus
  rapprochés, ce qui les fait changer d'avis encore plus souvent (donc encore plus de frais).

## Décision (2.9.10, 12/12/2026)

Christophe a choisi l'option 1 : l'agent trader (argent fictif) n'entre plus que dans le sens de
l'**agent tendance de fond** (journalier, EMA 20/50). Achat si elle est haussière, vente à découvert
si elle est baissière, rien si elle est indécise ou pas encore chargée. Il ne sort sur « changement
d'avis » que quand elle se retourne (stop, objectif, durée minimale, pause, veto du risque et marché
fermé restent actifs). Les autres agents restent affichés pour information et ne déclenchent plus rien.

## 2.9.11 : humeur de la foule (12/12/2026)

Nouvelles données gratuites, sans clé : indice peur/avidité (alternative.me, 3 233 jours) et taux de
financement des contrats perpétuels (Binance, 2 191 relevés par crypto sur 2 ans). Seuils fixés à
l'avance, jamais ajustés sur le banc : peur ≤ 20 = achat, avidité ≥ 80 = vente ; financement ≥ +0,03 %/8 h
= vente, ≤ −0,01 % = achat. Les flux vers les plateformes n'ont pas de source gratuite sans clé.

| Agent | Avance après un achat (24 h) | Avance après une vente | Le suivre, achat + vente |
|---|---|---|---|
| Peur/avidité | −0,05 % (positive 1/6) | +2,33 % mais seulement 24 h de signaux | perd 6/6 (−45 % moy.) |
| Financement | +0,14 % (positive 4/6) | +4,32 % (1 seul marché, 32 h) | perd 6/6 (−62 % moy.) |

Sur ces 2 ans, la peur est restée « extrême » très longtemps pendant la baisse : acheter la peur a perdu.
**Aucun nouvel agent ne passe le test** : l'agent trader continue de suivre seulement la tendance de fond.
Les deux nouveaux agents votent pour information (famille « humeur de la foule », une seule voix) et
sont notés en direct à 24 h.

Autres changements 2.9.11 : familles d'agents (tendance courte, cassure, moniteur et consensus = une
seule voix « élan court terme ») ; chaque agent noté sur son horizon (carnet et moniteur 1 h, élan,
oscillateurs, marché, actualité et analyste 4 h, humeur de la foule et tendance de fond 24 h) ; mise
réglée pour perdre environ 1 % du capital au stop (mode actif, entre 20 € et 200 €) ; l'analyste IA
reçoit le bulletin en direct des agents et le résultat de ce banc.
