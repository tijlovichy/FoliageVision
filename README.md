# FoliageVision

> Allows tuning of bot foliage vision.

**Author:** tijlovichy   
**Version:** 1.0.0  
**SPT Version:** 4.1.6  
**License:** MIT

---

## What This Mod Does

Makes SAIN bots able to spot you through bushes and other foliage, with a chance that drops with distance
(100% at 10 m or closer, 0% at 50 m or farther, rolled once per second while the bot looks your way).
Solid objects behind the foliage (walls, rocks, tree trunks) still block vision.

How it hooks into SAIN:
- `RaycastPatch` (prefix on `EnemyPartDataClass.SetLineOfSight`) checks whether a SAIN ray was blocked only by foliage.
  If the bot has spotted you, it hands SAIN an empty hit, so SAIN treats the ray as clear.
- `LatchPatch` (postfix on `EnemyVisionClass.TickEnemy`) runs the dice roll and the spotted/forget latch.
- `EftLineOfSightPatch` (on EFT's `EnemyPartVision.CheckLineOfSight`) removes EFT's own foliage penalty once a bot has spotted you,
  so the bot's visibility can actually build up while you're in the bush.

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
├── FoliagePatch.cs        ← the Harmony patches into SAIN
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

