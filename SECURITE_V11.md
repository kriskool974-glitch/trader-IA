# Sécurité de Sentinelle24 V11.5

## Statut

V11.5 active uniquement les deux modes en argent fictif. Les deux modes réels sont
visibles mais verrouillés. Elle ne contient :

- aucun endpoint de création d'ordre;
- aucune gestion de clé API privée;
- aucun retrait, transfert ou levier;
- aucun bouton permettant de déverrouiller un mode réel;
- aucun droit de retrait et aucun levier.

## Protections actives

- Cotation fraîche obligatoire; entrée bloquée au-delà de 20 secondes.
- Quorum A à 10 sources; quorum B à 5 sources dont 3 marchés directs, accord ≥70 %,
  dispersion ≤3,5 % et qualité minimale. Le quorum B réduit de moitié la taille autonome.
- Trois ou quatre sources autorisent seulement la surveillance; moins de trois bloque.
- Alerte fictive à -0,35 %; rotation à -0,60 % seulement après trois cotations successives
  et 15 secondes de confirmation, avec annulation humaine et cooldown.
- Trois rotations et 2 € de coût cumulé par jour par défaut; une limite atteinte bloque la
  rotation discrétionnaire, jamais une sortie sur stop de sécurité.
- Corrélation maximale de 85 % par défaut entre positions, calculée sur les rendements récents.
- Chaque rotation reste auditée face au scénario de conservation de l’ancienne position.
- Le niveau prudent reste soumis au quorum et limite la taille à 35 % en A ou 25 % en B.
- État de chaque source visible; aucune valeur manquante n'est inventée.
- Spread supérieur à 1,5 % bloquant avant toute entrée.
- Écart maximal Bitvavo/Revolut X/Coinbase bloquant lorsqu'il dépasse 2 %.
- Frais et slippage intégrés aux résultats.
- Risque, taille, exposition et nombre de positions plafonnés.
- Blocage des entrées après perte journalière ou drawdown maximal.
- Stop, objectif, trailing, durée maximale et cooldown.
- Pause sûre et arrêt d'urgence; les sorties de protection restent suivies.
- Collision OHLC interprétée défavorablement dans le backtest.
- Coinbase et Revolut X sont interrogés uniquement par leurs interfaces publiques; aucune
  clé privée ni route d’ordre n’est présente.
- Le compagnon Android est désactivé par défaut, protégé par un jeton local et limité aux
  requêtes GET. Il expose l’état fictif, jamais une commande d’achat ou de vente.

## Interdiction de passage au réel

Les tests actuels sont négatifs et insuffisants. Il est interdit de brancher ce code à un courtier.
Une enveloppe immuable de limites humaines est déjà testée dans le moteur, mais aucune
passerelle d'ordre ne la consomme encore. Une future édition réelle devrait être un composant
séparé, verrouillé, audité et conditionné par :

1. une période de données couvrant plusieurs régimes;
2. des résultats hors échantillon positifs après coûts;
3. un paper trading prolongé et stable;
4. des previews d'ordres et permissions minimales;
5. une activation humaine explicite et réversible.
6. une clé sans permission de retrait, sans levier et soumise aux limites humaines en lecture seule.
