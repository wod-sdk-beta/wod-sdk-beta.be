# Geo.Geohash

*Base-32 geohash — a short string whose shared prefix length implies proximity.*

Useful as a cheap spatial-index key (group nearby points by prefix) and for proximity bucketing.

| Member | Role |
|---|---|
| `GeohashMapper.Encode(coordinate, precision)` | Coordinate → geohash (precision 1–12; higher = finer) |
| `GeohashMapper.Decode(hash)` | Hash → `GeoBoundingBox` of the cell (`.Center` for the point) |
| `GeohashMapper.DecodeCenter(hash)` | Hash → centre `GeoCoordinate` |
| `GeohashMapper.Adjacent(hash, direction)` | Neighbouring cell in one direction |
| `GeohashMapper.Neighbors(hash)` | The 8 surrounding cells (N, NE, E, SE, S, SW, W, NW) |

```csharp
string cell = GeohashMapper.Encode(new GeoCoordinate(41.311, 69.240), 7);  // "tx35p87"
var search = new[] { cell }.Concat(GeohashMapper.Neighbors(cell));         // 3×3 proximity window
```

Precision guide: 5 chars ≈ 5 km, 7 ≈ 150 m, 9 ≈ 5 m. Static, pure algorithm.
