# Journal GoldenEye24

## Correctifs de robustesse (post-alpha.1)

- rejet des cotations horodatées dans le futur ;
- validation complète des portefeuilles et rotations restaurés localement ;
- démarrage préservé face à un état d’apprentissage incomplet ;
- pagination conservée pour le format historique des bougies Coinbase ;
- couverture hors connexion portée à 130 autotests.

## v1.0.0-alpha.1

- création d’une branche indépendante depuis Sentinelle24 V11.5.2 ;
- nouvelle identité GoldenEye24 et exécutable `GoldenEye24.exe` ;
- ajout du moteur `GoldenEye Ensemble v1` à cinq experts explicables ;
- ajout de l’accord des experts, du mouvement attendu et de la marge après coûts ;
- ajout du Bouclier Sentinelle anti-bruit et anti-surrotation ;
- ajout du suivi de l’heure en cours et des 60 minutes glissantes ;
- passage des graphiques de secours sur l’API publique Coinbase actuelle et régulation
  commune des appels Revolut X à une requête par seconde ;
- extension de l’apprentissage aux poids des experts, du momentum et des sources ;
- migration en lecture des états Sentinelle24 et stockage GoldenEye indépendant ;
- durcissement du compagnon Android : jeton 192 bits, fragment d’URL et en-tête dédié ;
- modes réels maintenus verrouillés ;
- résultats hors échantillon encore insuffisants pour revendiquer un avantage rentable.
