# More Games shelf

Initialize the SDK with `PromotionsEnabled = true`, the HTTPS `AppUrl`, and the publishable key. Register a shelf placement and publish a lineup containing icon renditions up to 1,024 pixels per edge.

Drag `MoreGamesShelf.prefab` into the scene. Set Store to `google_play` or `app_store` and Placement to the registered shelf key. Call `SetAudience` with the game's current presentation decision, child status, optional age and language. Press the sample's More Games button or bind your own button to `OpenMoreGames`.

The SDK prefetches icons on refresh. Open the shelf when `ShardPilotSdk.IsPromotionReady` returns true. The sample starts a refresh if a button press finds no ready icons. Tap a card with an eligible demo or its primary **Play** button to try the demo. Use **Open** for the store. Close the demo to return to the shelf. The shelf opens store pages and reports eligible visible card activity through the existing analytics consent gate.
