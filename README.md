# Sai Matchmaking Demo

English | [Tiếng Việt](README.vi.md)

A Unity sample project that shows how to add online matchmaking to a game with the **Sai Server Unity SDK**. It covers the whole flow: sign in, find or create a match, play it, and return to the lobby.

- **Play the demo:** https://play.unity.com/en/games/a900c7b5-65b1-457f-97b1-de9e96186d2f/v100dev
- **Download the SDK:** https://github.com/SaiGame-studio/ss-unity/releases
- **Matchmaking guide:** https://server.saigame.studio/tutorials/guides/matchmaking-modes

## What it shows

| Scene&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; | Purpose |
|---|---|
| `0-login` | Register or sign in with a password (2FA supported) or Google |
| `1-lobby` | Choose a mode, use quick play, parties, rooms and invites, add bots, run the matchmaking tests |
| `3-match` | A small last-player-standing match: click a player to hit them. Every client replays the same action log from the server |

Bots are real accounts signed in from the same client, so you can test multiplayer cases alone.

## Run it in Unity

1. Clone this repo and open it with **Unity 6000.7.0f1**. The SDK is already included in `Assets/SaiGame`.
2. Open `Assets/_demo/Scenes/0-login.unity` and press **Play**.
3. Register or sign in, then start a match from the lobby.

The demo connects to the production Sai Server, so it needs an internet connection.

## Use it in your own game

1. Download the SDK from the [releases page](https://github.com/SaiGame-studio/ss-unity/releases) and import it into your project.
2. Add the `SaiServer` prefab to your scene and set your Game ID.
3. Use the scripts in `Assets/_demo/Scripts` as a reference.

See the [SDK README](Assets/SaiGame/README.md) for more.

## Video

[![Watch the video on YouTube](https://img.youtube.com/vi/TMaGpJL7-bs/maxresdefault.jpg)](https://www.youtube.com/watch?v=TMaGpJL7-bs)

▶ Click the image to watch on YouTube.
