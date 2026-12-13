# Trader IA V2 : stratégies validées hors échantillon (13/12/2026)

**Rien ici n'est une garantie.** Ce sont des simulations sur le passé, en argent fictif. Le trading réel reste
verrouillé (`LiveExecutionGate` inchangé). Aucune stratégie ne doit passer en réel sur la seule base de ce rapport.

## Ce qui a été ajouté au moteur

- `src/Sentinelle24.Core/WalkForwardLab.cs` : **validation walk-forward ancrée**.
  1. On coupe l'historique : 40 % pour l'apprentissage de départ, puis 5 tranches de test.
  2. Avant chaque tranche, on choisit les réglages (par exemple SMA 100 ou 200) sur **tout le passé** depuis le début
     (début fixe = « ancré »), sans regarder la tranche.
  3. On applique ces réglages à la tranche **sans les revoir**. Le signal est calculé à la clôture d'une bougie
     et exécuté à l'**ouverture de la bougie suivante**. Aucune donnée future n'est lue (vérifié par autotest :
     changer la dernière tranche ne change rien aux tranches d'avant).
  4. Seules les tranches de test comptent. On compare à la **simple détention** sur la même période
     (elle paie aussi un achat et une vente au comptant).
- **Verdicts**, fixés à l'avance, identiques pour toutes les stratégies :
  - `NON_CONCLUANT` : moins de 30 trades hors échantillon (trop peu pour conclure, même si le résultat est beau) ;
  - `PERDANT` : perd de l'argent hors échantillon, frais compris ;
  - `FRAGILE` : gagne, mais moins que la simple détention, ou gagne sur moins de la moitié des tranches ;
  - `PROMETTEUR_A_CONFIRMER` : gagne, plus que la détention, sur au moins la moitié des tranches. À confirmer en argent fictif, pas plus.
- **Nouvelle stratégie « Détention filtrée par la tendance »** : investi quand la clôture est au-dessus de la
  moyenne simple (SMA 100 ou 200), hors marché sinon ; hystérésis 0 % ou 2 % (entrée au-dessus de SMA × 1,02,
  sortie sous SMA × 0,98) ; pas de stop. Achat seul (comme au comptant réel).
- **Cassure avec filtre de régime SMA 200** : achat quand la clôture dépasse le plus haut des 20 (ou 55) bougies
  précédentes et reste au-dessus de la SMA 200 ; sortie sous le plus bas des 10 (ou 20) bougies ou sous la SMA 200.
- Comparées avec les règles déjà présentes : **agent tendance de fond** (EMA 10/30, 20/50 ou 30/100, achat seul ;
  en bougies d'un jour avec 20/50, c'est la règle que suit l'agent trader depuis la 2.9.10) et les règles du labo
  (tendance EMA 50/200, rebond RSI, cassure 48 bougies).
- **Achat en ordre limite (frais maker 0,40 %)** en option : ordre au prix de la clôture précédente, rempli seulement
  si le prix passe en dessous pendant la bougie (sinon on réessaie à la suivante). La vente reste au marché.
- `CoinbasePublicClient.GetCandleHistoryAsync` : historique public Coinbase long (sans clé), par lots de 350 bougies.
- Le moteur avait déjà `BacktestEngine.RunWalkForward` (tranches successives, sans choix de réglages) et
  `StrategyLab.WalkForwardDailyTrend` (fenêtre glissante d'un an, tendance de fond seulement) : ils sont gardés tels quels ;
  `WalkForwardLab` les complète (choix ancré, toutes les familles, verdicts, comparaison à la détention).

## Données et frais

- Bougies publiques Coinbase **BTC-EUR, ETH-EUR, XRP-EUR** en 1 h, 6 h et 1 jour, du 01/01/2018 au 12/12/2026
  (téléchargées le 13/12/2026). XRP a été retiré de Coinbase en 2021 puis recoté en juillet 2023 : seule la période
  continue depuis le 10/07/2023 est utilisée, donc l'échantillon XRP est bien plus court.
- Hors échantillon : du 31/07/2021 au 12/12/2026 pour BTC et ETH, du 24/11/2024 au 12/12/2026 pour XRP.
- Frais du comptant Coinbase (docs/AUDIT.md) : achat 0,60 %, vente 0,60 %, glissement 0,05 % de chaque côté,
  soit **1,3 % l'aller-retour**. Variante limite : achat 0,40 % sans glissement.
- « Net » = rendement après frais sur toute la période hors échantillon ; « Perte max » = pire baisse depuis un sommet.

## Résumé en clair

1. **En bougies d'une heure, tout perd**, sur les 3 cryptos, à cause des frais (de −2 % à −100 % ; tous les cas en 1 h sont PERDANT ou, faute de trades, NON_CONCLUANT avec une perte).
   Confirmé : c'est le même constat que le projet voisin et que le banc des agents (docs/AGENTS_BANC.md).
2. **Détention filtrée par la tendance** : en 6 h et en 1 jour, elle **bat la simple détention sur BTC et ETH**
   avec une **perte maximale plus faible** (BTC 6 h : +165 % contre +24 %, perte max 50 % contre 74 %).
   Mais elle fait très peu de trades : **NON_CONCLUANT** dans la plupart des cas. Seule exception :
   ETH en 6 h (52 trades) sort `PROMETTEUR_A_CONFIRMER`, et le reste avec les 3 découpages testés.
   Sur XRP, elle **perd de l'argent** (−24 % à −36 %), un peu moins que la détention (−49 %) : pas d'avantage utile.
3. **Cassure + filtre SMA 200 sur ETH en 6 h** : `PROMETTEUR_A_CONFIRMER` (+173 %, 43 trades, perte max 42 %),
   confirmé avec le découpage 50 %, mais `FRAGILE` avec le découpage 30 % (moins bien que la détention). Sur BTC 6 h : `FRAGILE`.
4. **Ordres limite (maker)** : quelques points de plus en général (BTC 6 h détention filtrée : +173 % contre +165 %),
   parfois moins (ETH 1 j : +31 % contre +38 %, XRP 1 j : −32 % contre −24 %). Ce n'est pas ce qui fait gagner ou perdre.
   Le simulateur compte les bougies où l'ordre n'est pas rempli (jusqu'à 45 en 1 h), ce qui fait rater des départs de hausse.
5. **L'agent tendance de fond actuel (EMA, achat seul) est `PERDANT`** en 1 h, 6 h et 1 j sur les 3 cryptos avec le
   découpage principal (BTC 1 j : −28 % contre +23 % pour la détention). Il entre et sort plus souvent (55 à 75 trades en 5 ans en bougies
   d'un jour) et les faux départs plus les frais de 1,3 % mangent le gain. En réel au comptant (achat seul), il ferait moins bien que la simple détention.
6. Tout dépend beaucoup de la période (voir la sensibilité plus bas) : avec un autre découpage, la détention fait +400 %
   et la plupart des stratégies font moins bien qu'elle. **Seul ETH en 6 h garde un verdict favorable partout.**

## Tableaux hors échantillon (découpage principal : 40 % d'apprentissage + 5 tranches)

« Agent tendance de fond (EMA) » : en 1 h et 6 h, c'est la même règle EMA appliquée à ces bougies ; l'agent de l'appli,
lui, travaille en bougies d'un jour (ligne « 1 j »). L'écart avec la détention est en points de pourcentage.

### BTC-EUR (hors échantillon : 2021-07-31 → 2026-12-12)

| Bougies | Stratégie | Achat | Net | Perte max | Trades | Détention : net / perte max | Écart avec la détention (points) | Verdict |
|---|---|---|---|---|---|---|---|---|
| 1 h | Détention filtrée par la tendance | marché | −69 % | 77 % | 116 | +25 % / 74 % | −94 % | PERDANT |
| 1 h | Détention filtrée par la tendance | limite | −62 % | 73 % | 116 | +25 % / 74 % | −87 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | marché | −98 % | 98 % | 315 | +25 % / 74 % | −122 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | limite | −96 % | 96 % | 315 | +25 % / 74 % | −121 % | PERDANT |
| 1 h | Agent tendance de fond (EMA) | marché | −100 % | 100 % | 1474 | +25 % / 74 % | −125 % | PERDANT |
| 1 h | Labo : tendance EMA 50/200 | marché | −99 % | 99 % | 385 | +25 % / 74 % | −124 % | PERDANT |
| 1 h | Labo : rebond RSI | marché | −52 % | 54 % | 41 | +25 % / 74 % | −77 % | PERDANT |
| 1 h | Labo : cassure 48 bougies | marché | −98 % | 98 % | 311 | +25 % / 74 % | −123 % | PERDANT |
| 6 h | Détention filtrée par la tendance | marché | +165 % | 50 % | 29 | +24 % / 74 % | +140 % | NON_CONCLUANT |
| 6 h | Détention filtrée par la tendance | limite | +173 % | 49 % | 29 | +24 % / 74 % | +148 % | NON_CONCLUANT |
| 6 h | Cassure + filtre SMA 200 | marché | +2 % | 45 % | 86 | +24 % / 74 % | −22 % | FRAGILE |
| 6 h | Cassure + filtre SMA 200 | limite | +11 % | 43 % | 86 | +24 % / 74 % | −13 % | FRAGILE |
| 6 h | Agent tendance de fond (EMA) | marché | −88 % | 90 % | 221 | +24 % / 74 % | −113 % | PERDANT |
| 6 h | Labo : tendance EMA 50/200 | marché | +10 % | 39 % | 82 | +24 % / 74 % | −14 % | FRAGILE |
| 6 h | Labo : rebond RSI | marché | +13 % | 8 % | 6 | +24 % / 74 % | −11 % | NON_CONCLUANT |
| 6 h | Labo : cassure 48 bougies | marché | +9 % | 57 % | 51 | +24 % / 74 % | −15 % | FRAGILE |
| 1 j | Détention filtrée par la tendance | marché | +135 % | 53 % | 18 | +23 % / 74 % | +112 % | NON_CONCLUANT |
| 1 j | Détention filtrée par la tendance | limite | +146 % | 53 % | 18 | +23 % / 74 % | +124 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | marché | +14 % | 38 % | 17 | +23 % / 74 % | −9 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | limite | +11 % | 42 % | 17 | +23 % / 74 % | −12 % | NON_CONCLUANT |
| 1 j | Agent tendance de fond (EMA) | marché | −28 % | 52 % | 63 | +23 % / 74 % | −51 % | PERDANT |
| 1 j | Labo : tendance EMA 50/200 | marché | +66 % | 47 % | 34 | +23 % / 74 % | +43 % | FRAGILE |
| 1 j | Labo : rebond RSI | marché | −21 % | 24 % | 3 | +23 % / 74 % | −44 % | NON_CONCLUANT |
| 1 j | Labo : cassure 48 bougies | marché | +1 % | 55 % | 16 | +23 % / 74 % | −21 % | NON_CONCLUANT |

### ETH-EUR (hors échantillon : 2021-07-31 → 2026-12-12)

| Bougies | Stratégie | Achat | Net | Perte max | Trades | Détention : net / perte max | Écart avec la détention (points) | Verdict |
|---|---|---|---|---|---|---|---|---|
| 1 h | Détention filtrée par la tendance | marché | −94 % | 95 % | 204 | −36 % / 80 % | −58 % | PERDANT |
| 1 h | Détention filtrée par la tendance | limite | −91 % | 93 % | 204 | −36 % / 80 % | −55 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | marché | −97 % | 98 % | 303 | −36 % / 80 % | −62 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | limite | −96 % | 97 % | 303 | −36 % / 80 % | −60 % | PERDANT |
| 1 h | Agent tendance de fond (EMA) | marché | −100 % | 100 % | 1431 | −36 % / 80 % | −64 % | PERDANT |
| 1 h | Labo : tendance EMA 50/200 | marché | −99 % | 99 % | 421 | −36 % / 80 % | −63 % | PERDANT |
| 1 h | Labo : rebond RSI | marché | −24 % | 32 % | 32 | −36 % / 80 % | +11 % | PERDANT |
| 1 h | Labo : cassure 48 bougies | marché | −98 % | 98 % | 304 | −36 % / 80 % | −62 % | PERDANT |
| 6 h | Détention filtrée par la tendance | marché | +125 % | 45 % | 52 | −35 % / 79 % | +160 % | PROMETTEUR_A_CONFIRMER |
| 6 h | Détention filtrée par la tendance | limite | +159 % | 44 % | 52 | −35 % / 79 % | +194 % | PROMETTEUR_A_CONFIRMER |
| 6 h | Cassure + filtre SMA 200 | marché | +173 % | 42 % | 43 | −35 % / 79 % | +208 % | PROMETTEUR_A_CONFIRMER |
| 6 h | Cassure + filtre SMA 200 | limite | +205 % | 40 % | 43 | −35 % / 79 % | +240 % | PROMETTEUR_A_CONFIRMER |
| 6 h | Agent tendance de fond (EMA) | marché | −79 % | 86 % | 208 | −35 % / 79 % | −44 % | PERDANT |
| 6 h | Labo : tendance EMA 50/200 | marché | −25 % | 61 % | 93 | −35 % / 79 % | +10 % | PERDANT |
| 6 h | Labo : rebond RSI | marché | −42 % | 45 % | 12 | −35 % / 79 % | −7 % | NON_CONCLUANT |
| 6 h | Labo : cassure 48 bougies | marché | +64 % | 51 % | 46 | −35 % / 79 % | +99 % | PROMETTEUR_A_CONFIRMER |
| 1 j | Détention filtrée par la tendance | marché | +38 % | 58 % | 18 | −36 % / 77 % | +74 % | NON_CONCLUANT |
| 1 j | Détention filtrée par la tendance | limite | +31 % | 59 % | 21 | −36 % / 77 % | +67 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | marché | +122 % | 35 % | 14 | −36 % / 77 % | +158 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | limite | +131 % | 35 % | 14 | −36 % / 77 % | +166 % | NON_CONCLUANT |
| 1 j | Agent tendance de fond (EMA) | marché | −62 % | 80 % | 63 | −36 % / 77 % | −27 % | PERDANT |
| 1 j | Labo : tendance EMA 50/200 | marché | −11 % | 56 % | 32 | −36 % / 77 % | +25 % | PERDANT |
| 1 j | Labo : rebond RSI | marché | +0 % | 0 % | 0 | −36 % / 77 % | +36 % | NON_CONCLUANT |
| 1 j | Labo : cassure 48 bougies | marché | +87 % | 58 % | 11 | −36 % / 77 % | +123 % | NON_CONCLUANT |

### XRP-EUR (hors échantillon : 2024-11-25 → 2026-12-12)

| Bougies | Stratégie | Achat | Net | Perte max | Trades | Détention : net / perte max | Écart avec la détention (points) | Verdict |
|---|---|---|---|---|---|---|---|---|
| 1 h | Détention filtrée par la tendance | marché | −74 % | 85 % | 64 | −48 % / 80 % | −27 % | PERDANT |
| 1 h | Détention filtrée par la tendance | limite | −71 % | 83 % | 64 | −48 % / 80 % | −23 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | marché | −51 % | 73 % | 101 | −48 % / 80 % | −3 % | PERDANT |
| 1 h | Cassure + filtre SMA 200 | limite | −48 % | 72 % | 101 | −48 % / 80 % | −0 % | PERDANT |
| 1 h | Agent tendance de fond (EMA) | marché | −100 % | 100 % | 463 | −48 % / 80 % | −52 % | PERDANT |
| 1 h | Labo : tendance EMA 50/200 | marché | −93 % | 96 % | 170 | −48 % / 80 % | −45 % | PERDANT |
| 1 h | Labo : rebond RSI | marché | −2 % | 19 % | 10 | −48 % / 80 % | +46 % | NON_CONCLUANT |
| 1 h | Labo : cassure 48 bougies | marché | −63 % | 80 % | 106 | −48 % / 80 % | −15 % | PERDANT |
| 6 h | Détention filtrée par la tendance | marché | −36 % | 71 % | 19 | −49 % / 79 % | +13 % | NON_CONCLUANT |
| 6 h | Détention filtrée par la tendance | limite | −33 % | 70 % | 19 | −49 % / 79 % | +16 % | NON_CONCLUANT |
| 6 h | Cassure + filtre SMA 200 | marché | +6 % | 53 % | 18 | −49 % / 79 % | +55 % | NON_CONCLUANT |
| 6 h | Cassure + filtre SMA 200 | limite | +4 % | 54 % | 20 | −49 % / 79 % | +53 % | NON_CONCLUANT |
| 6 h | Agent tendance de fond (EMA) | marché | −50 % | 74 % | 67 | −49 % / 79 % | −0 % | PERDANT |
| 6 h | Labo : tendance EMA 50/200 | marché | −44 % | 73 % | 36 | −49 % / 79 % | +5 % | PERDANT |
| 6 h | Labo : rebond RSI | marché | −14 % | 24 % | 2 | −49 % / 79 % | +35 % | NON_CONCLUANT |
| 6 h | Labo : cassure 48 bougies | marché | −60 % | 83 % | 20 | −49 % / 79 % | −11 % | NON_CONCLUANT |
| 1 j | Détention filtrée par la tendance | marché | −24 % | 67 % | 8 | −49 % / 79 % | +25 % | NON_CONCLUANT |
| 1 j | Détention filtrée par la tendance | limite | −32 % | 70 % | 12 | −49 % / 79 % | +17 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | marché | −16 % | 63 % | 5 | −49 % / 79 % | +33 % | NON_CONCLUANT |
| 1 j | Cassure + filtre SMA 200 | limite | −15 % | 63 % | 5 | −49 % / 79 % | +34 % | NON_CONCLUANT |
| 1 j | Agent tendance de fond (EMA) | marché | −22 % | 63 % | 32 | −49 % / 79 % | +27 % | PERDANT |
| 1 j | Labo : tendance EMA 50/200 | marché | −23 % | 66 % | 17 | −49 % / 79 % | +27 % | NON_CONCLUANT |
| 1 j | Labo : rebond RSI | marché | +0 % | 0 % | 0 | −49 % / 79 % | +49 % | NON_CONCLUANT |
| 1 j | Labo : cassure 48 bougies | marché | −11 % | 61 % | 4 | −49 % / 79 % | +38 % | NON_CONCLUANT |

## Détail des tranches (achat au marché)

ETH-EUR 6 h, détention filtrée par la tendance (réglage choisi à chaque fois : SMA 100, hystérésis 2 %) :

| Tranche | Période | Stratégie | Détention |
|---|---|---|---|
| 1 | 31/07/2021 → 27/08/2022 | +47 % | −27 % |
| 2 | 27/08/2022 → 23/09/2023 | −14 % | −1 % |
| 3 | 23/09/2023 → 19/10/2024 | +12 % | +62 % |
| 4 | 19/10/2024 → 15/11/2025 | +49 % | +14 % |
| 5 | 15/11/2025 → 12/12/2026 | +7 % | −51 % |

ETH-EUR 6 h, cassure + filtre SMA 200 (réglage choisi : cassure 55 / sortie 20) :

| Tranche | Période | Stratégie | Détention |
|---|---|---|---|
| 1 | 31/07/2021 → 27/08/2022 | +41 % | −27 % |
| 2 | 27/08/2022 → 23/09/2023 | −18 % | −1 % |
| 3 | 23/09/2023 → 19/10/2024 | +28 % | +62 % |
| 4 | 19/10/2024 → 15/11/2025 | +83 % | +14 % |
| 5 | 15/11/2025 → 12/12/2026 | +1 % | −51 % |

BTC-EUR 6 h, détention filtrée par la tendance (SMA 200, hystérésis 2 %) :

| Tranche | Période | Stratégie | Détention |
|---|---|---|---|
| 1 | 31/07/2021 → 27/08/2022 | −23 % | −43 % |
| 2 | 27/08/2022 → 23/09/2023 | +31 % | +23 % |
| 3 | 23/09/2023 → 19/10/2024 | +112 % | +151 % |
| 4 | 19/10/2024 → 15/11/2025 | +27 % | +32 % |
| 5 | 15/11/2025 → 12/12/2026 | −3 % | −47 % |

Lecture : le filtre de tendance gagne surtout en **évitant les grandes baisses** (tranches 1 et 5) et fait moins bien que
la détention pendant les fortes hausses (tranche 3). C'est une protection, pas une machine à gains.

## Sensibilité au découpage (achat au marché)
| Marché | Bougies | Stratégie | 30 % + 6 tranches | 40 % + 5 tranches (principal) | 50 % + 4 tranches |
|---|---|---|---|---|---|
| BTC-EUR | 6 h | Détention filtrée par la tendance | +446 % (dét. +413 %, 43 tr.) PROMETTEUR_A_CONFIRMER | +165 % (dét. +24 %, 29 tr.) NON_CONCLUANT | +180 % (dét. +131 %, 22 tr.) NON_CONCLUANT |
| BTC-EUR | 6 h | Cassure + filtre SMA 200 | +266 % (dét. +413 %, 89 tr.) FRAGILE | +2 % (dét. +24 %, 86 tr.) FRAGILE | +19 % (dét. +131 %, 67 tr.) FRAGILE |
| BTC-EUR | 6 h | Agent tendance de fond (EMA) | −79 % (dét. +413 %, 258 tr.) PERDANT | −88 % (dét. +24 %, 221 tr.) PERDANT | −82 % (dét. +131 %, 189 tr.) PERDANT |
| BTC-EUR | 1 j | Détention filtrée par la tendance | +837 % (dét. +403 %, 20 tr.) NON_CONCLUANT | +135 % (dét. +23 %, 18 tr.) NON_CONCLUANT | +160 % (dét. +131 %, 13 tr.) NON_CONCLUANT |
| BTC-EUR | 1 j | Cassure + filtre SMA 200 | +349 % (dét. +403 %, 18 tr.) NON_CONCLUANT | +14 % (dét. +23 %, 17 tr.) NON_CONCLUANT | +28 % (dét. +131 %, 13 tr.) NON_CONCLUANT |
| BTC-EUR | 1 j | Agent tendance de fond (EMA) | +96 % (dét. +403 %, 75 tr.) FRAGILE | −28 % (dét. +23 %, 63 tr.) PERDANT | −37 % (dét. +131 %, 55 tr.) PERDANT |
| ETH-EUR | 6 h | Détention filtrée par la tendance | +939 % (dét. +369 %, 60 tr.) PROMETTEUR_A_CONFIRMER | +125 % (dét. −35 %, 52 tr.) PROMETTEUR_A_CONFIRMER | +90 % (dét. +35 %, 43 tr.) PROMETTEUR_A_CONFIRMER |
| ETH-EUR | 6 h | Cassure + filtre SMA 200 | +261 % (dét. +369 %, 65 tr.) FRAGILE | +173 % (dét. −35 %, 43 tr.) PROMETTEUR_A_CONFIRMER | +72 % (dét. +35 %, 38 tr.) PROMETTEUR_A_CONFIRMER |
| ETH-EUR | 6 h | Agent tendance de fond (EMA) | −57 % (dét. +369 %, 250 tr.) PERDANT | −79 % (dét. −35 %, 208 tr.) PERDANT | −74 % (dét. +35 %, 178 tr.) PERDANT |
| ETH-EUR | 1 j | Détention filtrée par la tendance | +407 % (dét. +347 %, 23 tr.) NON_CONCLUANT | +38 % (dét. −36 %, 18 tr.) NON_CONCLUANT | +3 % (dét. +35 %, 13 tr.) NON_CONCLUANT |
| ETH-EUR | 1 j | Cassure + filtre SMA 200 | +933 % (dét. +347 %, 15 tr.) NON_CONCLUANT | +122 % (dét. −36 %, 14 tr.) NON_CONCLUANT | +64 % (dét. +35 %, 12 tr.) NON_CONCLUANT |
| ETH-EUR | 1 j | Agent tendance de fond (EMA) | +48 % (dét. +347 %, 72 tr.) FRAGILE | −62 % (dét. −36 %, 63 tr.) PERDANT | −52 % (dét. +35 %, 51 tr.) PERDANT |
| XRP-EUR | 6 h | Détention filtrée par la tendance | +19 % (dét. +31 %, 22 tr.) NON_CONCLUANT | −36 % (dét. −49 %, 19 tr.) NON_CONCLUANT | −33 % (dét. −65 %, 11 tr.) NON_CONCLUANT |
| XRP-EUR | 6 h | Cassure + filtre SMA 200 | +140 % (dét. +31 %, 24 tr.) NON_CONCLUANT | +6 % (dét. −49 %, 18 tr.) NON_CONCLUANT | −7 % (dét. −65 %, 12 tr.) NON_CONCLUANT |
| XRP-EUR | 6 h | Agent tendance de fond (EMA) | +1 % (dét. +31 %, 80 tr.) FRAGILE | −50 % (dét. −49 %, 67 tr.) PERDANT | −53 % (dét. −65 %, 50 tr.) PERDANT |
| XRP-EUR | 1 j | Détention filtrée par la tendance | +32 % (dét. +30 %, 11 tr.) NON_CONCLUANT | −24 % (dét. −49 %, 8 tr.) NON_CONCLUANT | −49 % (dét. −65 %, 8 tr.) NON_CONCLUANT |
| XRP-EUR | 1 j | Cassure + filtre SMA 200 | +75 % (dét. +30 %, 7 tr.) NON_CONCLUANT | −16 % (dét. −49 %, 5 tr.) NON_CONCLUANT | −27 % (dét. −65 %, 3 tr.) NON_CONCLUANT |
| XRP-EUR | 1 j | Agent tendance de fond (EMA) | +28 % (dét. +30 %, 36 tr.) FRAGILE | −22 % (dét. −49 %, 32 tr.) PERDANT | −51 % (dét. −65 %, 25 tr.) NON_CONCLUANT |

## Limites (à lire avant toute décision)

- **Beaucoup d'essais** : 3 cryptos × 3 tailles de bougies × 6 familles × 2 modes d'achat. Sur autant d'essais,
  un ou deux résultats favorables peuvent venir du hasard. Le seul cas favorable stable (ETH 6 h) porte sur **une seule
  crypto** et environ 50 trades.
- **Peu de trades** pour les stratégies lentes : 13 à 30 trades en 5 ans, c'est trop peu pour mesurer un avantage.
- **Une seule histoire** : 2021-2026 contient deux grandes baisses que le filtre a évitées. Rien ne dit que la suite
  ressemblera au passé.
- Ordres limite simulés simplement (bougie par bougie, il faut que le prix passe sous la limite) : en réel, le remplissage
  peut être pire.
- Pas de pertes liées aux pannes, aux retraits de marché (cas XRP 2021) ni aux impôts.
- Paires en euros (celles de l'appli) ; le projet voisin a pu utiliser d'autres paires ou d'autres dates, d'où des
  écarts (par exemple sur XRP, la détention filtrée perd ici moins que la détention au lieu de faire moins bien).

## Ce qui est confirmé et ce qui ne l'est pas (par rapport au projet voisin)

| Constat du projet voisin | Dans trader-IA (frais 1,3 %) |
|---|---|
| En 1 h, tout perd à cause des frais | **Confirmé** (BTC, ETH, XRP, toutes les familles) |
| Détention filtrée bat la détention sur BTC et ETH en 6 h et 1 j, perte max plus faible | **Confirmé** avec le découpage principal (4 cas sur 4) |
| … mais NON_CONCLUANT faute de trades | **Confirmé** sauf ETH 6 h (52 trades → PROMETTEUR_A_CONFIRMER) |
| Moins bien sur XRP | **En partie** : perd de l'argent sur XRP (−24 % à −36 %), mais un peu moins que la détention (−49 %) |
| Cassure + filtre SMA 200 sur ETH 6 h : PROMETTEUR_A_CONFIRMER | **Confirmé** (découpages 40 % et 50 %), FRAGILE avec 30 % |
| Les ordres limite ajoutent quelques points et font rater des départs | **Confirmé** : en général quelques points de plus, parfois moins |

## Choix de la taille de bougie (complément du 13/12/2026)

Bougies de 2 h, 4 h, 8 h et 12 h fabriquées à partir des bougies d'1 h Coinbase (2018 → 12/12/2026), même méthode, mêmes frais
(1,3 % l'aller-retour), achat au marché. Net hors échantillon, contre la détention, pour les 3 découpages (30 % / 40 % / 50 %) :

| Bougies | BTC détention filtrée | ETH détention filtrée |
|---|---|---|
| 2 h | +99 / −1 / +4 % (dét. +403 / +28 / +121 %) : PERDANT ou FRAGILE | +340 / +64 / +35 % : bat la détention |
| 4 h | +295 / +132 / +109 % : 2 fois sur 3 sous la détention | +608 / +46 / +44 % : bat la détention |
| **6 h** | **+462 / +190 / +188 %** : bat la détention 3 fois sur 3 | **+848 / +137 / +93 %** : bat la détention 3 fois sur 3 |
| 8 h | +462 / +69 / +152 % : bat la détention 3 fois sur 3 | +788 / +70 / +68 % : bat la détention 3 fois sur 3 |
| 12 h | +1 049 / +156 / +151 % : bat la détention 3 fois sur 3 | +939 / +114 / +95 % : bat la détention 3 fois sur 3 |
| 1 j | +830 / +133 / +158 % : bat la détention, trop peu de trades | +431 / +39 / +3 % : moins bien que la détention avec le découpage 50 % |

Lecture : en dessous de 6 h, les frais reprennent le dessus sur BTC ; de 6 h à 12 h, c'est une zone stable (pas un pic isolé dû au hasard).
**6 h est retenu** : meilleur résultat d'ensemble sur les deux cryptos, perte max la plus faible avec le découpage principal (BTC 50 %, ETH 45 %),
assez de trades pour juger, et c'est une taille de bougie fournie directement par Coinbase.
Les chiffres en 6 h diffèrent un peu du tableau principal (bougies recomposées à partir de l'1 h) : même conclusion.

## Branché sur l'agent trader (Trader AI V2, argent fictif)

- `TrendHold.cs` : la règle évaluée sur les bougies de 6 h **closes** (la bougie en cours est ignorée), avec environ 500 jours d'historique
  public Coinbase. Les réglages (SMA 100 ou 200, hystérésis 0 ou 2 %) sont choisis comme dans la validation : meilleur résultat net
  sur l'historique disponible.
- L'agent « tendance de fond » donne cet avis sur BTC et ETH. Sur les autres marchés il garde l'ancienne règle, pour information.
- L'agent trader, sur les cryptos : **achat seul, uniquement BTC-EUR et ETH-EUR**, sans levier (x1), sans objectif ni stop serré
  (c'est ce qui a été validé), mise d'un quart du capital fictif ; sortie quand la clôture 6 h casse sous la moyenne. Plus aucune vente
  à découvert sur crypto, plus aucun achat sur les autres cryptos. Actions, ETF et indices : comportement inchangé.
- Le veto du gardien du risque, la pause, l'arrêt d'urgence et le verrou du trading réel restent actifs.
- Autotests : `TrendHoldTests.cs` (cas « V2 6 h : … »).

## Actions, ETF, indices, matières premières et forex (complément du 13/12/2026, version 2.11)

Même méthode : bougies d'un jour Yahoo Finance (jusqu'à 20 ans), validation walk-forward ancrée avec
3 découpages (30 % + 6 tranches, 40 % + 5, 50 % + 4), frais 0,1 % par ordre + 0,05 % de glissement.
Trois règles testées : détention filtrée (SMA 100/200), cassure + filtre SMA 200, et l'ancienne règle
de l'agent trader (EMA 20/50).

- **Aucune règle ne bat la simple détention** sur les actions et ETF (sauf NVDA de justesse) : sur ces marchés,
  « acheter et garder » rapporte plus. La détention filtrée gagne moins mais perd moins dans les krachs.
- **L'ancienne règle EMA 20/50 perd** sur la plupart des marchés (CAC 40 −56 %, DAX −50 %, Euro Stoxx −60 %,
  tout le forex négatif) alors que l'agent la suivait jusqu'ici en achat ET vente x2. Elle ne sert plus à entrer.
- **Forex** : aucune des 3 règles ne gagne (USD, GBP, CHF, JPY, AUD, CAD) → l'agent n'y achète pas.
- **Gaz, blé, argent, Brent, Total, Sanofi, Euro Stoxx 50, Coinbase (action)** : détention filtrée négative
  dans au moins un découpage ou perte max pire que la détention → l'agent n'y achète pas.

Marchés retenus pour l'agent trader (détention filtrée positive dans les 3 découpages ET perte max plus faible
que la simple détention ; doublons retirés : S&P 500 = SPY, Nasdaq 100 = QQQ, MSCI World = CW8, or = GLD,
mini-contrats) : SPY, CW8, QQQ, GLD, DAX, CAC 40, Dow Jones, Microsoft, Apple, Nvidia, Alphabet, Amazon,
Meta, LVMH, Airbus.

Exemples (découpage 40 % + 5, rendement hors échantillon, perte max entre parenthèses) :

| Marché | Détention filtrée | Simple détention | Ancienne règle EMA |
|---|---|---|---|
| SPY (S&P 500) | +93 % (26 %) | +241 % (34 %) | −26 % |
| CW8 (MSCI World) | +86 % (27 %) | +236 % (34 %) | 0 % |
| QQQ (Nasdaq 100) | +223 % (24 %) | +510 % (36 %) | +49 % |
| DAX | +70 % (26 %) | +156 % (39 %) | −45 % |
| CAC 40 | +10 % (26 %) | +100 % (39 %) | −52 % |
| Dollar US | +4 % (19 %) | +13 % (20 %) | −26 % |

Attention : la liste a été choisie après avoir vu ces résultats (biais de sélection). Sur les actions, cette règle
protège le capital plus qu'elle ne l'augmente ; pour un placement long terme, la simple détention d'un ETF
monde a fait mieux sur cette période.

Branchement (2.11) : bougies d'un jour (5 ans Yahoo, rechargées toutes les 2 h, bougie du jour ignorée tant
qu'elle n'est pas close), achat seul x1 sans stop ni objectif, sortie quand la clôture repasse sous la moyenne,
seulement quand le marché est ouvert. Jusqu'à 8 positions « détention » (cryptos comprises), un huitième du
capital fictif chacune.

## Suite proposée (non faite ici)

- Faire tourner en **argent fictif** la détention filtrée par la tendance (SMA 100, hystérésis 2 %, bougies de 6 h) et la cassure
  filtrée sur ETH, en parallèle de l'agent trader actuel, pendant plusieurs mois, avant toute discussion sur le réel.
- Ne pas brancher ces règles sur l'agent trader sans décision explicite de l'utilisateur.

## Reproduire

Sur le PC (Windows, PowerShell), depuis la racine du dépôt :

```powershell
dotnet run -c Release --project src\Sentinelle24.ResearchRunner -- --v2 v2 --depuis 2018-01-01 --jusqua 2026-12-13 BTC-EUR ETH-EUR XRP-EUR
dotnet run -c Release --project src\Sentinelle24.ResearchRunner -- --v2 v2 --depuis 2018-01-01 --jusqua 2026-12-13 --apprentissage 0.3 --tranches 6 BTC-EUR ETH-EUR XRP-EUR
dotnet run -c Release --project src\Sentinelle24.ResearchRunner -- --v2 v2 --depuis 2018-01-01 --jusqua 2026-12-13 --apprentissage 0.5 --tranches 4 BTC-EUR ETH-EUR XRP-EUR
```

Résultats dans `v2\v2-0.4-5.txt` (et `.json`), `v2\v2-0.3-6.txt`, `v2\v2-0.5-4.txt`. Les bougies téléchargées sont gardées
dans `v2\` (un fichier par marché et par taille de bougie) : les relances suivantes donnent exactement les mêmes chiffres.
Le premier lancement télécharge environ 225 000 bougies publiques Coinbase (sans clé, 2 minutes environ).
Coinbase peut corriger d'anciennes bougies : un nouveau téléchargement peut décaler légèrement les chiffres.

Autotests : `powershell -ExecutionPolicy Bypass -File .\VALIDER_GOLDENEYE24.ps1` (cas « V2 : … »).
