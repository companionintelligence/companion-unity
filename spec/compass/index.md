# Compass location in builds

Scan, Avatar and Compass build from one project, and only Compass uses the device's location. The builder defines the
build's product (`COMPANION_PRODUCT_<X>`, in `Assets/Build/Editor/BuildProfile.cs`), passes it to Unity with each build
(`Assets/Build/Editor/CLI.cs`), and gives each product its own application id. The geo package's iOS plug-in,
`CompanionGeoLocation.mm`, carries Compass's define as a define constraint in its import settings, and Unity puts a
native plug-in into a build only when the build's defines meet its constraints. `ProductPluginGuard`
(`Assets/Build/Editor/ProductPlugins.cs`) stops every build, of any product and on any platform, while a product-only
plug-in has lost its constraint. The location purpose string comes from `UsageText.Location`
(`Assets/Build/Editor/PlayerConfigurator.cs`), which is empty for the other products. CoreLocation, the Android location
permissions, and a purpose string for a Compass iPhone build whose Info.plist has none come from `CompassBuildHooks`
(`Assets/Apps/Compass/Editor/CompassBuildHooks.cs`), which acts on Compass's application id only. The geo package's C#
location sources, the Companion.Geo.Unity assembly, reach only Compass's players through that assembly's define
constraint, `UNITY_EDITOR || COMPANION_PRODUCT_COMPASS`. The model leaves them out.

The model builds any product for an iPhone, an Android device or a Mac, in any order, and lets the plug-in's import
settings lose their constraint and get it back. `tools/check-isolation.py` checks built iOS and Android artifacts for the
same plug-in, CoreLocation, purpose string and permission rules.

## Story: Location stays out of Scan and Avatar

> As a person using Scan or Avatar, I want their builds to carry no geo plug-in, CoreLocation, location permission or
> location purpose string, so that those apps cannot ask where I am.

### A build carries the geo plug-in where Unity's define constraints allow it

A build that the guard lets through adds one artifact. The guard lets a build through only while the plug-in keeps its
constraint. It also checks Scan's capture plug-in, and core's Keychain plug-in and its privacy manifest, which the model
leaves out: a problem with them only stops more builds.

```quint
type Product = Scan | Avatar | Compass
type Platform = Ios | Android | MacOs
type Artifact = {
  product: Product,
  platform: Platform,
  geoPlugin: bool,
  coreLocation: bool,
  locationText: bool,
  locationPermission: bool,
}
type Builds = { geoConstrained: bool, built: Set[Artifact], stopped: bool }

pure val initial: Builds = { geoConstrained: true, built: Set(), stopped: false }

pure def geoPluginIn(s: Builds, product: Product, platform: Platform): bool =
  platform == Ios and (not(s.geoConstrained) or product == Compass)

pure def artifact(s: Builds, product: Product, platform: Platform): Artifact = {
  product: product,
  platform: platform,
  geoPlugin: geoPluginIn(s, product, platform),
  coreLocation: platform == Ios and product == Compass,
  locationText: platform == Ios and product == Compass,
  locationPermission: platform == Android and product == Compass,
}

pure def guardPasses(s: Builds): bool = s.geoConstrained

pure def build(s: Builds, product: Product, platform: Platform): Builds =
  if (guardPasses(s)) { ...s, built: s.built.union(Set(artifact(s, product, platform))) }
  else { ...s, stopped: true }
```

### No build but Compass's carries the geo plug-in

```quint
pure def alwaysGeoPluginOnlyInCompass(s: Builds): bool =
  s.built.forall(a => a.geoPlugin implies a.product == Compass)
```

### Only Compass's builds get a location purpose string, CoreLocation or location permissions

```quint
pure def alwaysLocationAddedOnlyToCompass(s: Builds): bool =
  s.built.forall(a => (a.coreLocation or a.locationText or a.locationPermission) implies a.product == Compass)
```

### Some run builds Scan or Avatar for an iPhone

```quint
pure def sometimesOtherAppOnIphone(s: Builds): bool =
  s.built.exists(a => a.product != Compass and a.platform == Ios)
```

## Story: Compass carries what location needs

> As a person using Compass, I want its builds to carry the plug-in, the permissions and the purpose string that
> location needs, so that the system can ask me before Compass reads where I am.

### Compass's builds carry what location needs

An iPhone build has the geo plug-in, CoreLocation and the purpose string. An Android build asks for fine and coarse
location.

```quint
pure def alwaysCompassCarriesLocation(s: Builds): bool =
  s.built.forall(a => a.product == Compass implies (
    (a.platform == Ios implies (a.geoPlugin and a.coreLocation and a.locationText)) and
    (a.platform == Android implies a.locationPermission)
  ))
```

### Some run builds Compass for an iPhone

```quint
pure def sometimesCompassOnIphone(s: Builds): bool =
  s.built.exists(a => a.product == Compass and a.platform == Ios)
```

## Story: A plug-in without its constraint stops the build

> As the owner, I want a build to stop when the geo plug-in has lost its define constraint, so that a reset import
> setting never puts location into every app.

### The import settings can lose the constraint and get it back

A reset in the Inspector or a rewritten `.meta` file drops the constraint. Setting it again in the import settings
restores it.

```quint
pure def canLoseConstraint(s: Builds): bool = s.geoConstrained

pure def loseConstraint(s: Builds): Builds = { ...s, geoConstrained: false }

pure def canRestoreConstraint(s: Builds): bool = not(s.geoConstrained)

pure def restoreConstraint(s: Builds): Builds = { ...s, geoConstrained: true }
```

### Some run stops a build

```quint
pure def sometimesBuildStopped(s: Builds): bool = s.stopped
```
