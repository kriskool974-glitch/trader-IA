# Audit externe (11/12/2026) et corrections 2.6

Audit de la v2.5.1 par ChatGPT (sans compte, dossier sans aucun secret) et par Claude (lecture du code).
Verdict commun : pas prêt pour le réel, faute d'avantage prouvé après frais.

Corrigé en 2.6.0 :
- **Bulletin sur un compte miroir du réel** : chaque trade des agents est rejoué comme au comptant
  Coinbase (achats seulement, 100 € par achat, frais 1,3 % l'aller-retour, glissement compris).
  Les ventes à découvert sont ignorées (impossibles en réel). 7 critères : ≥ 100 achats, ≥ 30 jours,
  gagnant après frais, gain moyen net ≥ +0,3 % par achat, gains ≥ 1,3 × pertes, pire baisse ≤ 15 %
  d'un compte de 1 000 €, aucune liquidation.
- **Vrai veto du risque** : risque ≥ 0,6 ⇒ score ramené sous 25 %, donc aucune entrée quel que soit
  l'avis de départ (avant : score × 0,3, un avis à 100 % pouvait encore entrer en mode Actif).
- **Tendance de fond notée à 24 h**, une fois par jour et par marché (avant : 30 min comme les autres).

Reste à faire (voir le rapport d'audit) : bougies fixes pour la tendance courte, notes sans
chevauchement pour les agents rapides, regrouper les agents redondants, taille selon la perte au stop,
labo avec période réservée et test glissant.
