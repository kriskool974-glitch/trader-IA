# Laboratoire de stratégies (11/12/2026)

Commande (sur le PC) : `dotnet run -c Release --project src\Sentinelle24.ResearchRunner -- --labo <dossier> BTC-EUR ETH-EUR ...`

Données : 2 ans de bougies 1 h Yahoo Finance (déc. 2024 → déc. 2026) pour BTC, ETH, SOL, XRP, ADA, LINK en euros.
Sur la période, garder la crypto a perdu de 52 % (BTC) à 89 % (ADA).
Frais : achat en ordre limite 0,40 % ou preneur 0,60 %, vente 0,60 %, glissement 0,05 % de chaque côté.
« Robuste » = au moins 20 trades, gagnant après frais sur chaque moitié de l'historique, facteur de profit ≥ 1,2.

| Stratégie | Résultat |
|---|---|
| Moteur GoldenEye (prudent ou frais réduits) | perd ~10 % sur chaque crypto, puis le coupe-circuit de 10 % l'arrête ; réussite 11 à 24 % |
| Tendance EMA 50/200, cassure 48 bougies (1 h et 4 h), achat seul | pertes de 10 % à 95 % |
| Rebond RSI en tendance | trop peu de trades pour conclure |
| Tendance de fond 20/50 journalière, achat seul | perd sur les 6 |
| Tendance de fond 20/50 journalière, achat + vente | gagne sur BTC (+19 %), ETH (+86 %), SOL (+21 %) ; perd sur XRP, ADA, LINK ; pire baisse 33 à 82 % |

Conclusion : aucune règle n'a un avantage prouvé après frais. La tendance de fond journalière
est la moins mauvaise, surtout grâce à la vente pendant une longue baisse : elle devient un
agent parmi d'autres (« Agent tendance de fond »), pas une stratégie à suivre seule.
Les agents restent en argent fictif ; le compte réel reste verrouillé tant que le bulletin
des agents (compte miroir du réel depuis la 2.6) n'a pas rempli ses 7 critères.
