# UniScript

UniScript is a Unity package with runtime lip-sync components and editor tools.

## Install

### Add from a Git URL

In the consuming project's `Packages/manifest.json`, add the repository URL:

```json
{
  "dependencies": {
    "com.ted.uniscript": "https://github.com/<owner>/<repository>.git"
  }
}
```

Replace the URL with the actual repository URL. For a tagged release, append `#<tag>`.

### Add from a local folder

In `Packages/manifest.json`, point to this package's absolute path:

```json
{
  "dependencies": {
    "com.ted.uniscript": "file:E:/path/to/UniScript"
  }
}
```

Alternatively, use Unity Package Manager's **Add package from disk...** and select this folder's `package.json`.

## Use

Add `LipsyncGM` to a character GameObject and configure its viseme slots and mouth bones. The package's editor utilities are available under **Tools > Lipsync GM** and in the component inspector. Runtime scripts are in `Runtime/`; Unity-only editor tools are in `Editor/`.

The runtime component types are `LipsyncGM` and `LipsyncGM_input`, available to scripts in the consuming project after Unity resolves the package.
