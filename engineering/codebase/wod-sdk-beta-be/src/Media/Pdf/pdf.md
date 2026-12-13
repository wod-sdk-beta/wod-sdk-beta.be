# Media.Pdf

PDF tools over PDFsharp (MIT; edit, write, protect, stamp) and PdfPig (Apache-2.0; information, text). No native
dependencies. Every call takes streams and returns bytes ready for `Results.File(result.Content, result.ContentType)`.

```csharp
builder.Services.AddPdfProcessing();                                // Media:Pdf in host configuration

var merged   = await pdf.MergeAsync([first, second], ct);
var excerpt  = await pdf.ExtractPagesAsync(file, PdfPageRange.Parse("3,1-2"), ct);   // subset and reorder
var locked   = await pdf.EncryptAsync(file, new PdfEncryptSpec { UserPassword = "open", OwnerPassword = "owner" }, ct);
var numbered = await pdf.AddPageNumbersAsync(file, new PdfPageNumberSpec { Format = "Page {page} of {total}" }, ct);
var album    = await pdf.FromImagesAsync(photos, new PdfImagesSpec { PageSize = PdfPageSize.A4 }, ct);
var text     = await pdf.ExtractTextAsync(file, cancellationToken: ct);
```

| Call | Does |
|---|---|
| `ReadInfoAsync` | page count, sizes and rotation, version, encryption, title/author/… |
| `MergeAsync` · `SplitAsync` | join in order · cut into parts of N pages |
| `ExtractPagesAsync` · `RemovePagesAsync` · `RotatePagesAsync` | subset/reorder · drop · turn by 90° steps |
| `FromImagesAsync` | one upright image per page (EXIF applied, photos re-encoded), A4/Letter/Legal/A3/A5 or image size |
| `CompressAsync` | embedded JPEG photos downscaled and re-encoded (kept only when smaller), streams deflated |
| `UpdateMetadataAsync` | title, author, subject, keywords, creator |
| `EncryptAsync` · `DecryptAsync` | AES-256 with open/owner passwords and permissions · removal keeping outlines and information |
| `ExtractTextAsync` | reading-order text per page; scanned pages without a text layer read empty |
| `ReadFormAsync` · `FillFormAsync` | AcroForm fields (text, check box, radio, combo, list) with options · fill by name, optionally locked read-only |
| `AddWatermarkAsync` · `AddPageNumbersAsync` | diagonal text stamp · `{page}`/`{total}` template at an anchor |

- Page lists: `PdfPageRange.Parse("1-3, 5, 8-")`; a descending run such as `5-3` reads backwards.
- Fonts: `Media:Pdf:Fonts:{family}` files, else platform families through SkiaSharp; `.ttc` faces are extracted.
  Installed as PDFsharp's fallback resolver, so an application's own resolver still wins. Bold is never simulated.
  A font file mounted after a first miss is found on the next lookup, and a change to `Media:Pdf` clears the face cache;
  a lookup that finds nothing, or only a platform stand-in for a configured file that is not there yet, is never remembered.
- One resolver per process: PDFsharp has a single global font resolver (`GlobalFontSettings`), and it caches every typeface it
  resolved. `AddPdfProcessing` registers a `PdfFontRepository` singleton that the first built `IPdfService` installs; the first
  repository in the process wins, so a second host or test container in the same process shares it and its own `Media:Pdf:Fonts`
  are not consulted by PDF stamps. A service built without DI installs one lazily the same way. PDFsharp keeps the typeface it
  resolved for a family and style, so a family already drawn in this process keeps that face until restart; the refresh covers the
  repository (first use of a family, a font mounted late, an option change before first use). `GlobalFontSettings.ResetFontManagement()`
  is public in PDFsharp 6.2.4, but the SDK never calls it: resetting global font state during a concurrent render is unsafe, and
  PDFsharp's own typeface cache persists until restart. If other code calls it, the SDK does not reinstall its resolver (the static
  install flag stays set), so do not call it in a host that uses the SDK's PDF service.
- Limits: `MaxInputBytes`, `MaxPages`. Refusals are `PdfRejectedException` with a `Reason` (`pdf_unreadable`,
  `pdf_password_required`, `pdf_password_invalid`, `pdf_page_range_invalid`, `pdf_empty`, `pdf_too_large`,
  `pdf_image_too_large`, `pdf_split_invalid`, `pdf_watermark_invalid`) → 400. A bad argument a user can send (a part
  size under 1, an empty password, empty watermark text) is a refusal too, never an `ArgumentException`.
- Untrusted-input budgets: `MaxImagePixels` (50 megapixels, read from a JPEG's header before `CompressAsync` allocates a
  pixel; a bigger image is `pdf_image_too_large`); `MaxTotalImagePixels` (400 megapixels, the headers of all the JPEGs one
  `CompressAsync` decodes together, checked before each decode; over it is `pdf_image_too_large`); `MaxTotalInputBytes` (250 MB, all the inputs of one merge or
  images-to-PDF); `MaxSplitParts` (500) and `MaxOutputBytes` (500 MB, the parts of one split together, since each part
  carries its own copy of the shared resources). A page list longer than `MaxPages` ranges is `pdf_page_range_invalid`,
  and extraction stops at `MaxPages` pages instead of importing the whole list first. Split observes cancellation per part.
- Stamps draw in unrotated page space; on a page with `/Rotate` they turn with it.
- PDFsharp locks a document after `Save`: reading `PageCount` or anything else then throws "already saved", so
  read first.
- Opening takes `PdfReader.Open(stream, mode, null)`; the source stream can be disposed right after `Open`.
- Forms: unknown names and values outside a field's options are refused; filled fields redraw in viewers
  (`NeedAppearances`). Flattening is not offered — `LockFields` makes a filled form read-only instead.
- Compression touches JPEG photos in RGB, gray or CMYK (ICC-based too); PNG-like images, masks and indexed colors stay.
- Not here: PDF → images needs PDFium natives and waits for a companion package.
