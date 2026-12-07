# The scene a game presents

`runtime/world/IFieldPresentation.cs` is the contract a game drives a realtime scene through: the field it shows, the characters it holds, the camera it looks with and the light it is lit by.

**Why a contract.** A game writes its scenes against this contract and not against the engine's own type, so the game can be built on another presentation engine that satisfies the same contract. The engine's `FieldScene` is the implementation: it answers the contract from its own state and adds nothing of its own to it. A game's scene code names the engine's type only where it makes the scene, and that is the one place another engine would change.

**What the contract names.** The models a game loads, the actors it places and shows, the surfaces of an actor's model it shows and hides, the camera it moves, the light and the fog it sets, the windows of dialogue it opens, and the material a picture is drawn with. It says nothing of how the scene is drawn: the vocabulary is the engine's own — positions, colours and textures — not a console's registers. The scene is a node of the game's tree, so the contract carries the node as well.

**A surface of a model's own.** A model is drawn in surfaces, and a game may show one of them or hide it (`SetActorSurfaceVisible`): a character of a game may be drawn in parts, and a script may show one part and hide another. The engine draws a hidden surface with a material that shows nothing, so it takes no light and casts no shadow, and the material it had is put back when the surface is shown again. A mesh holds a limited number of surfaces, and a model with more than that is refused rather than drawn short.

**What it leaves to the game.** The game's own rules — what a script means, which place a scene shows, what a character does — stay in the game. The engine owns the mechanics of the scene: the walkmeshes, the surface a point stands on, the actor under the player's control, the depth of field and the screen's own pictures.

**What a following camera watches.** A following camera stands its eye off the followed actor's feet by the geometry the game gives it and watches half a unit above them. A game whose console watches a point higher on the body gives that height (`SetCameraFocusHeight`): the watched point and the eye then rise together, so the camera keeps the pitch the game named about that point. Null restores the default.

**Depth of field.** `SetDepthOfField` blurs what lies beyond a far distance, nearer than a near distance, or both, reaching its amount over each transition; null turns it off. The game turns its console's own depth test into distances; the engine draws the blur with the camera's attributes.

**A texture's own level.** A surface may ask to be drawn from its texture's own level only (`PortableSurface.Mipmapped = false`): it keeps the scene's nearest or smooth filter but takes no mipmaps, so the thin lines of a console that sampled no mipmaps stay drawn at a distance.

**A window's colour.** A dialogue box may name its own fill (`PortableDialogueBox.Fill`), drawn unedged unless it names an edge as well; a box that names none takes the scene's own frame.
