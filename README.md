# FoliageVision

> Allows tuning of bot foliage vision.

**Author:** tijlovichy   
**Version:** 1.0.0  
**SPT Version:** 4.1.6  
**License:** MIT

---

## What This Mod Does

Lets SAIN bots notice you through bushes and other foliage, but gradually, through a **suspicion meter**
per bot. While you're hidden by foliage and a bot looks your way, its meter fills; when it's full, the bot
has spotted you and can see and shoot through the foliage. A bot that already sees you in the open
keeps tracking you when you step into a bush. Bots lose you once they haven't actually seen you for
2 seconds (you went behind a wall, or they looked away) or you walk out of range. The bot then
remembers you for 5 minutes: its meter stays at half, and only after that drains back to 0.
A bot that has spotted you twice within that memory fills its meter 1.5x faster from then on.
Solid objects behind the foliage (walls, rocks, tree trunks) still block vision, and so does more than
8 m of foliage (about four bushes): nobody sees through that, even a bot that had already spotted you.
Between 2 and 8 m of foliage, a bot that has spotted you aims worse the thicker it gets: its aim point
wanders up to 1 m around you, because it can't see exactly where you are.

Squads talk: when a bot spots you, its squadmates within 30 m start remembering you too (meter at half
for 5 minutes). Pushing through foliage is noisy: moving faster than 1 m/s inside a bush within 25 m of
a bot raises its meter even when it looks away, but noise alone only gets it to 0.75. It still has
to see you to spot you. Bots looking for cover also check solid objects first: a bush counts as 15 m
farther away than it is, so a bot only hides in a shrub when nothing solid is close. For this, a
bush's woody stem collider counts as part of the bush (by its name, e.g. `filbert`), while a tree trunk
stays solid. SAIN only accepts a cover spot if the object hides the bot, and it tests that at the top of
the object; for a tall tree that is the thin tip, so trees were refused. The mod tests tall solid cover at
1.5 m (a standing bot's body) instead, so thick trunks now count as cover.

How fast the meter fills depends on:
- **distance** (beyond 50 m: never)
- **foliage thickness** (measured along the bot's line of sight)
- **your stance** (prone / crouched / standing) and **movement** (still to sprinting)
- **light** (time of day, the bot's night vision, your flashlight)
- **shooting**: each shot a bot sees you fire from the foliage gives a big jump
- **rustling**: moving through foliage near a bot (heard, not seen; tops out at 0.75)

Every value above can be changed in-game in the F12 menu (BepInEx Configuration Manager), under
FoliageVision: distances, fill and drain times, every factor, memory time, the repeat-spot multiplier,
the see-through cutoff, the aim scatter, squad sharing, rustling and the cover penalty. There is also an on/off switch and a diagnostic log switch
(off by default; turn it on when tuning: it also shows which bushes make up the measured thickness, and
every 5 s how many solid and bush cover spots SAIN accepted and why it refused solid ones).
Changes apply immediately, no restart needed.

Foliage is recognised by EFT's own bullet-material label (`GrassHigh` / `GrassLow`), with object names as fallback.
A bush only counts if the bot's whole line of sight to you is free of terrain and solid objects.

How it hooks into SAIN and EFT (see the comments in the code for details):
- `RaycastPatch` (prefix on SAIN's `EnemyPartDataClass.SetLineOfSight`): detects foliage-only hits and their thickness;
  once you're spotted, hands SAIN an empty hit, so SAIN treats the ray as clear.
- `LatchPatch` (postfix on SAIN's `EnemyVisionClass.TickEnemy`): the suspicion meter and spotted/forget latch.
- `EftLineOfSightPatch` (on EFT's `EnemyPartVision.CheckLineOfSight`): removes EFT's own foliage penalty once you're spotted.
- `ShotPatch` (postfix on EFT's `Player.OnMakingShot`): counts your shots.
- `AimScatterPatch` (postfix on EFT's `BotAimingData.UpdateEndTargetPoint`): adds aim error through thick foliage.
- `CoverPriorityPatch` (postfix on SAIN's `SainBotCoverData.HandleLists`): ranks foliage lower when bots pick cover.
- `TreeCoverCheckPatch` (prefix on SAIN's `CoverAnalyzer.CheckLineOfSightToTarget`): tests tall solid cover such as tree trunks at body height.
- `CoverStatsPatch` (postfix on SAIN's `CoverAnalyzer.CheckCreateNewCoverPoint`): counts accepted and refused cover for the diagnostic log.

---

## Requirements

- [SPT](https://sp-mod.com/) 4.1.2 or later 4.1.x installed (BepInEx is included)
- .NET SDK (`netstandard2.1`-compatible) for building from source

---

## Building

```sh
cd FoliageVision
dotnet build -c Release
```

The PostBuild target automatically copies the compiled DLL to your SPT installation's `BepInEx\plugins\` folder.
The project also packages the mod into a distributable `FoliageVision.zip` ready to be uploaded.

---

## Installation

1. Build the project (see above) **or** download the latest release DLL.
2. Copy `FoliageVision.dll` to `<SPT install>\BepInEx\plugins\`.
3. Launch SPT as usual.

---

## Project Structure

```
FoliageVision/
├── FoliageVision.csproj   ← project file with DLL references
├── Plugin.cs              ← BepInEx plugin entry point
├── FoliagePatch.cs        ← the Harmony patches into SAIN and EFT
├── FoliageDetection.cs    ← is this foliage, and how thick is it
├── SuspicionMeter.cs      ← the meter's factors and tuning
├── README.md
└── .gitignore
```

---

## Learning Resources

| Resource | URL |
|---|---|
| BepInEx | https://docs.bepinex.dev/ |
| SPT Client Mod Migration (4.1) | https://wiki.sp-tushonka.com/en/modding/SPT_41_Modding/Client_40_to_41 |
| SPT Wiki Modding Resources | https://wiki.sp-tushonka.com/en/modding/Modding_Resources |


---

