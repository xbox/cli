---
title: Achievement images
description: Upload, get, list, and download XBOX achievement images.
---

# Achievement images

`xbox xbl achievement-image` uploads PNG images for a title's achievements and reads back the
images registered for it. `--scid` takes the title's service configuration identifier (SCID).
`upload` returns an `iconImageId` to put in the title's achievement configuration.

| Command | Effect |
| --- | --- |
| `achievement-image upload` | Upload a new image and register it for the SCID. |
| `achievement-image get` | Look up one registered image. |
| `achievement-image list` | List the images registered for a title. |
| `achievement-image download` | Save full images and thumbnails under `--dest`. |

## Options

| Option | Command | Required | Description |
| --- | --- | --- | --- |
| `--scid <guid>` | all | For `upload`; for the others, this or `--title-id` | SCID of the XBOX title. |
| `--title-id <id>` | `get`, `list`, `download` | Or `--scid` | XBOX title ID, such as `1234ABCD`. See [Title targeting](../xbl.md#title-targeting). |
| `--seller-id <id>` | all | No | Partner Center seller ID. Defaults as [Context](../context.md) describes, then to your only seller. |
| `--file <path>` | `upload` | Yes | Local `.png` file, exactly **1920 × 1080 pixels** and at most **20 MiB**. |
| `--asset-id <guid>` | `get`, `download` | For `get`; one of `--asset-id` or `--all` for `download` | Asset ID returned by `upload` or found with `list`. |
| `--all` | `download` | Alternative to `--asset-id` | Download every image registered for the title. |
| `--dest <directory>` | `download` | Yes | Save each image and its thumbnail in a subfolder named for its asset ID. |
| `--output <format>` | all | No | `terminal` (default), `table`, `json`, or `json-compact`. |

Without `--scid` or `--title-id`, `get`, `list`, and `download` use the title set as
[Context](../context.md) describes. `upload` takes only `--scid`, so you name the configuration
it adds the image to. A title bound to another title shares that title's configuration, images
included. To find a title's SCID, run `xbox xbl config status --scope title --title-id 1234ABCD`,
and use its `scid` field.

## Examples

Upload an image:

```bash
xbox xbl achievement-image upload --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --seller-id 1234567 --file achievement-1920x1080.png
```

Save the title, then pass the `assetId` that `upload` returns to verify the image, and to
download it and its thumbnail into `achievement-images/<assetId>/`:

```bash
xbox context set title-id 1234ABCD

xbox xbl achievement-image get --asset-id 11111111-2222-3333-4444-555555555555 --output json-compact

xbox xbl achievement-image download --asset-id 11111111-2222-3333-4444-555555555555 --dest achievement-images
```

List every image registered for the title, and download them all:

```bash
xbox xbl achievement-image list --title-id 1234ABCD --output table

xbox xbl achievement-image download --title-id 1234ABCD --all --dest achievement-images --output table
```

## Output

By default, `upload` and `get` show the image's asset ID, CDN file, size, type, and URL, and `list`
shows a row for each image. With `--output json`, `upload` and `get` return one image object, and
`list` returns an array of them, or `[]`. Each object has the service's fields, such as `assetId`, `cdnUrl`, `thumbnailCdnUrl`,
`widthInPixels`, and `heightInPixels`, plus `iconImageId`, which equals `assetId`:

```json
{
  "assetId": "11111111-2222-3333-4444-555555555555",
  "iconImageId": "11111111-2222-3333-4444-555555555555"
}
```

Copy `iconImageId` into the title's `achievements2017.xml` configuration:

```xml
<IconImageId>11111111-2222-3333-4444-555555555555</IconImageId>
```

Their tables show `ASSET ID`, `CDN FILENAME`, `WIDTH`, `HEIGHT`, `IMAGE TYPE`, and `PUBLIC`.
JSON output also has the full CDN URLs and other fields.

By default, `download` shows how many images it saved and each one's asset ID and folder. With
`--output json`, it returns a manifest: an object with `assetId`, `destination`, `imagePath`,
`thumbnailPath`, `imageBytes`, and `thumbnailBytes` for `--asset-id`, or an array of them for
`--all`. Its table shows `ASSET ID` and `DESTINATION`. Files with the same names are replaced,
and other files in the asset folder are kept. If a download fails, that asset's existing files
are left as they were; with `--all`, folders already downloaded stay.

A failed command exits 1 and writes the error to stderr. When the service rejects the image,
the error lists each validation message. When `upload`'s outcome is unknown, it exits 3; see
[Production safety and upload recovery](#production-safety-and-upload-recovery).

## Production safety and upload recovery

Every upload registers a new image, even of the same file, and the CLI never retries one. If
`upload` reports that its outcome is unknown, the image might have been registered: run the `get`
or `list` command it prints on stderr before uploading again, and use the existing asset ID if
you find your image. Ctrl+C before the registration is sent registers nothing.

To inspect the full image and thumbnail, download them:

```bash
xbox xbl achievement-image download --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --asset-id 11111111-2222-3333-4444-555555555555 --dest achievement-images
```

`upload` doesn't ask before it registers an image, and `--confirm` doesn't apply to it. See
[Safety and destructive operations](../../safety.md).
