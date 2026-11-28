# LocalDub.NET

**Français** | [English](https://github.com/odahan/VideoDubbing/blob/main/README.md)

## LocalDub OpenAI 10.1.0

L’édition OpenAI utilise un compte ChatGPT connecté pour traduire et raccourcir des phrases entières. Elle s’appuie sur la même installation audio locale pour la transcription, la synthèse vocale et le mixage.

| Langue | README de l’édition OpenAI | Manuel |
| --- | --- | --- |
| Français | [README](https://github.com/odahan/VideoDubbing/blob/main/srcOpenAI/README.FR.md) | [Manuel utilisateur](https://github.com/odahan/VideoDubbing/blob/main/srcOpenAI/MANUAL.FR.md) |
| English | [README](https://github.com/odahan/VideoDubbing/blob/main/srcOpenAI/README.md) | [User manual](https://github.com/odahan/VideoDubbing/blob/main/srcOpenAI/MANUAL.EN.md) |

## LocalDub.NET avec Ollama

LocalDub.NET est un pipeline local de doublage français ↔ anglais pour les vidéos à un seul locuteur. L’orchestration est écrite en C#/.NET ; FFmpeg, whisper.cpp, Ollama et Chatterbox s’exécutent localement. Aucune donnée de la vidéo n’est envoyée à un service cloud.

La vidéo d’origine n’est jamais modifiée. Pour `demo.mp4`, LocalDub crée `demo-EN.mp4` à côté de la source ainsi que :

- `demo-EN.wav` : voix anglaise complète, calée depuis `00:00:00`, PCM 48 kHz/24 bits ;
- `demo-EN.srt` : sous-titres anglais ;
- `demo-EN.json` : segments, traductions, timings et paramètres du traitement.

Les exemples ci-dessous utilisent le sens par défaut, français → anglais US.

## Guides utilisateur

Choisissez votre langue :

- [Guide utilisateur en français](https://github.com/odahan/VideoDubbing/blob/main/src/LocalDub.NET/README.md)
- [English user guide](https://github.com/odahan/VideoDubbing/blob/main/src/LocalDub.NET/README.EN.md)

L’outil séparé de gestion des profils vocaux possède aussi sa [documentation](https://github.com/odahan/VideoDubbing/blob/main/src/LocalDub.Voices/README.md).

## Sens du doublage

Les deux éditions proposent par défaut le français → anglais US. Choisissez **Anglais → français** dans le menu ou passez `--direction en-fr` en ligne de commande. Les exports français portent le suffixe `-FR` dans l’édition locale et `-FR-OpenAI` dans l’édition OpenAI.

La synthèse française nécessite une installation fonctionnelle de Chatterbox Multilingual V3. Choisissez un profil français ou indiquez un WAV local avec `--voice french-reference --reference "voix-fr.wav"`. La commande `setup` standard installe Chatterbox Turbo pour l’anglais. Les guides des éditions détaillent les prérequis.

## Pipeline

1. Extraction d’un master audio 48 kHz avec FFmpeg.
2. Séparation facultative de la voix et de l’accompagnement avec Demucs.
3. Conversion de la parole en mono 16 kHz puis transcription de la langue source avec whisper.cpp.
4. Traduction contextuelle par lots avec OllamaSharp et Microsoft Agent Framework.
5. Synthèse anglaise segmentée avec Chatterbox-Turbo.
6. Reformulation des phrases trop longues, puis accélération habituellement limitée à 1,15×.
7. Placement de chaque phrase à son timestamp et création d’un WAV de la durée exacte de la vidéo.
8. Création du SRT et d’une nouvelle vidéo `-EN` sans réencoder l’image.

Le traducteur principal est déchargé avant Chatterbox afin de libérer la VRAM. Les éventuelles reformulations utilisent ensuite le modèle léger `granite4.2:3b`.

## Prérequis

- Windows 64 bits ;
- SDK .NET 10 ;
- carte NVIDIA avec pilote récent ;
- Ollama installé et démarré ;
- environ 20 à 30 Go libres pour les outils, environnements et modèles.

La configuration fournie utilise `gemma4:12b` pour la traduction et `granite4.2:3b` pour les reformulations de timing. Un autre modèle Ollama peut être choisi dans `appsettings.json` ou avec `--model`.

## Installation automatique

Depuis la racine du dépôt :

```powershell
dotnet run --project src/LocalDub.NET -- setup
```

Cette commande installe dans `.localdub/`, sans modifier les installations CUDA ou Ollama existantes : FFmpeg, whisper.cpp CUDA et `large-v3-turbo`, `uv` et trois environnements Python 3.11 isolés, Chatterbox-Turbo, Demucs, Kokoro et deux références masculines américaines générées localement.

Une connexion Internet est nécessaire pendant cette première préparation. Les doublages suivants fonctionnent hors ligne. La commande est relançable après interruption : les outils et modèles prêts sont conservés et le traitement reprend à la première étape incomplète.

Vérification :

```powershell
dotnet run --project src/LocalDub.NET -- doctor
```

## Choix d’une voix

Le setup génère deux références masculines américaines utilisées par Chatterbox-Turbo :

- `michael-us` : voix grave et professionnelle, profil par défaut ;
- `adam-us` : voix plus énergique et affirmée ;
- `narrator-us` : voix féminine intégrée d’origine de Chatterbox.

Auditionner un profil :

```powershell
dotnet run --project src/LocalDub.NET -- voices audition --voice michael-us
```

Vous pouvez employer une référence personnelle propre de 6 à 10 secondes, en français ou en anglais, avec une seule voix et sans musique ni réverbération. Placez-la dans `voices/`, utilisez-la ponctuellement dans l’assistant, ou créez un profil réutilisable avec le gestionnaire de voix :

```powershell
dotnet run --project src/LocalDub.Voices
```

## Doublage interactif

Ouvrez [RunWithMenu.bat](https://github.com/odahan/VideoDubbing/blob/main/RunWithMenu.bat) pour lancer l’édition Ollama sous Windows. La commande suivante ouvre le même assistant.

```powershell
dotnet run --project src/LocalDub.NET
```

Il demande la vidéo, le sens de doublage, le type de production, le traitement audio, la voix, le glossaire, les termes à préserver et le modèle Ollama, puis affiche la sortie prévue avant confirmation. Vous pouvez préremplir seulement le chemin :

```powershell
dotnet run --project src/LocalDub.NET -- dub --input "D:\Videos\demo.mp4"
```

## Doublage automatisé

```powershell
dotnet run --project src/LocalDub.NET -- dub `
  --input "D:\Videos\demo.mp4" `
  --audio-mode separate `
  --production video `
  --voice michael-us `
  --voice-variant stable `
  --glossary ai `
  --preserve "SRP,SOLID,DRY,MAF,Semantic Kernel" `
  --model gemma4:12b `
  --yes
```

Une sortie `-EN` existante bloque l’exécution. `--overwrite` autorise uniquement son remplacement ; la vidéo source reste protégée. Ajoutez `--production wav` pour créer seulement le WAV anglais calé, le SRT et le JSON, sans reconstruire de vidéo.

## Modes audio

### `separate`

Demucs estime une piste vocale et une piste d’accompagnement, retire la voix française puis ajoute la voix anglaise. Ce mode convient généralement aux vidéos parlées sur fond musical. La séparation n’est pas parfaite : sur un contenu musical, un vocodeur, un chœur ou un son proche d’une voix peut aussi être retiré. Les stems restent dans `output/work/` pour contrôle.

### `duck`

La piste originale est fortement atténuée pendant la voix anglaise, puis remonte progressivement. Ce mode préserve mieux les démonstrations musicales, mais la voix française peut rester légèrement audible.

### `external-mix`

La nouvelle vidéo contient uniquement la piste anglaise. Le WAV `-EN.wav`, calé depuis zéro, peut être posé à `00:00:00` dans DaVinci Resolve ou un autre logiciel pour refaire le mixage final avec les pistes originales.

## Glossaires et reprise après interruption

Deux exemples sont fournis :

- `glossaries/ai.json` pour l’informatique, MAF et l’IA ;
- `glossaries/synths.json` pour la musique et les synthétiseurs.

Utilisez le nom du fichier sans extension avec `--glossary`. `--preserve` ajoute des termes propres à une vidéo sans modifier le JSON.

Les transcriptions, stems et traductions sont conservés dans `output/work/`. Une relance avec la même vidéo et les mêmes options les réutilise ; le dossier de travail change automatiquement si la vidéo, le mode audio, le modèle Ollama ou le glossaire change.

## Compilation et tests

```powershell
dotnet restore LocalDub.NET.slnx -m:1
dotnet build LocalDub.NET.slnx --configuration Release -m:1
dotnet test LocalDub.NET.slnx --configuration Release -m:1
```

## Limites de la V1

- un seul locuteur ;
- synchronisation contrainte par phrase, sans modification visuelle des lèvres ;
- qualité de séparation dépendante du contenu ;
- installation automatique ciblée Windows/NVIDIA.

## Licences et monétisation

Le code du projet est fourni sous la [licence d'utilisation privée LocalDub.NET](https://github.com/odahan/VideoDubbing/blob/main/Licence.FR.md). **Lisez et respectez cette licence avant toute utilisation du projet.** L'utilisation privée et non commerciale est gratuite ; l'utilisation commerciale exige l'accord écrit préalable de l'auteur. Les outils et modèles conservent leurs licences respectives. Chatterbox et ses poids officiels sont annoncés sous licence MIT ; whisper.cpp est sous licence MIT. Vérifiez toujours les licences des modèles Ollama et des références vocales que vous choisissez avant une publication monétisée.

## Vérifications de fonctionnement

`doctor` vérifie le serveur Ollama configuré, les modèles installés, l’exécution de FFmpeg, les imports Python et l’accès CUDA. Les applications et les tests ciblent .NET 10 (`net10.0`) ; `global.json` conserve la famille de SDK .NET 10.

`Whisper.MaxSegmentCharacters` limite les segments de transcription à 200 caractères par défaut, avec découpage aux mots. LocalDub retire les doublons sans durée déjà couverts par une entrée voisine, puis valide les repères. Granite reçoit les graphies du glossaire présentes dans le texte courant. LocalDub écarte les reformulations vides ou trop longues.

Le pipeline conserve le clip mesuré le plus court et le texte correspondant. Le SRT est écrit après la sélection de la narration finale. Si le clip le plus court dépasse encore le plafond de vitesse configuré, le rendu s’arrête avec l’identifiant du segment. Vous pouvez corriger sa traduction dans le fichier de travail `segments.json` avant de relancer.

Le cache tient compte des modèles, des réglages de transcription, d’audio et de timing, du profil vocal et du contenu de sa référence audio. Un changement de ces paramètres crée un nouveau dossier de travail ; les anciens restent disponibles. Le [rapport de révision](https://github.com/odahan/VideoDubbing/blob/main/PROJECT_REVIEW.md) détaille les vérifications du 20 octobre 2026.
