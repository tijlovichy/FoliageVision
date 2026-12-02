# FoliageVision

> Allows tuning of bot foliage vision.

**Author:** tijlovichy   
**Version:** 1.0.0  
**SPT Version:** 4.1.6  
**License:** MIT

---

## What This Mod Does

Describe what your mod does here.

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

