using SkiaSharp;

namespace LastWaveStreamDeck.Services;

public sealed class RenderedCluster : IDisposable
{
    private readonly SKBitmap _canvasBitmap;
    private readonly int _minCol;
    private readonly int _minRow;
    private readonly int _tileSize;

    public RenderedCluster(SKBitmap canvasBitmap, int minCol, int minRow, int tileSize)
    {
        _canvasBitmap = canvasBitmap;
        _minCol = minCol;
        _minRow = minRow;
        _tileSize = tileSize;
    }

    public SKBitmap ExtractTile(TileRegistration tile)
    {
        var offsetX = tile.HasCoordinates ? (tile.Column - _minCol) * _tileSize : 0;
        var offsetY = tile.HasCoordinates ? (tile.Row - _minRow) * _tileSize : 0;

        var slice = new SKBitmap(_tileSize, _tileSize, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(slice);
        var src = new SKRect(offsetX, offsetY, offsetX + _tileSize, offsetY + _tileSize);
        var dst = new SKRect(0, 0, _tileSize, _tileSize);

        using var image = SKImage.FromBitmap(_canvasBitmap);
        canvas.DrawImage(image, src, dst);
        return slice;
    }

    public void Dispose()
    {
        _canvasBitmap.Dispose();
    }
}

public static class LastWaveTileRenderer
{
    public const int TileSize = 144;
    private const float CompactTextStripHeight = 96f;
    private const float LargeTextStripHeight = 140f;
    private const float BrightLuminanceThreshold = 135f;

    private static readonly SKSamplingOptions HighQualitySampling =
        new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private static readonly SKTypeface BoldTypeface =
        SKTypeface.FromFamilyName(
            "Segoe UI",
            SKFontStyleWeight.Bold,
            SKFontStyleWidth.Normal,
            SKFontStyleSlant.Upright) ?? SKTypeface.Default;

    private static readonly SKTypeface SemiBoldTypeface =
        SKTypeface.FromFamilyName(
            "Segoe UI",
            SKFontStyleWeight.SemiBold,
            SKFontStyleWidth.Normal,
            SKFontStyleSlant.Upright) ?? SKTypeface.Default;

    private sealed record ContrastColors(SKColor Foreground, SKColor Shadow, SKColor Track, bool IsDarkOnLight);

    public static RenderedCluster RenderCluster(
        IReadOnlyList<TileRegistration> cluster,
        LastWavePlaybackState playbackState,
        LastWaveAudioStatus audioStatus)
    {
        var minCol = int.MaxValue;
        var maxCol = int.MinValue;
        var minRow = int.MaxValue;
        var maxRow = int.MinValue;

        var coordLookup = new Dictionary<(int Col, int Row), TileRegistration>();
        foreach (var tile in cluster)
        {
            var col = tile.HasCoordinates ? tile.Column : 0;
            var row = tile.HasCoordinates ? tile.Row : 0;

            if (col < minCol) minCol = col;
            if (col > maxCol) maxCol = col;
            if (row < minRow) minRow = row;
            if (row > maxRow) maxRow = row;

            coordLookup[(col, row)] = tile;
        }

        var gridCols = maxCol - minCol + 1;
        var gridRows = maxRow - minRow + 1;

        var canvasWidth = gridCols * TileSize;
        var canvasHeight = gridRows * TileSize;

        var bitmap = new SKBitmap(canvasWidth, canvasHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        var hasCover = DrawClusterBackground(canvas, bitmap.Width, bitmap.Height, playbackState);

        // Keep an unmodified snapshot of the background for accurate local luminance sampling.
        using var backgroundSnapshot = bitmap.Copy();

        var playGroups = FindPlayGroups(cluster, coordLookup);
        var tilesWithBottomStrip = new HashSet<string>(StringComparer.Ordinal);
        var claimedTextStripCells = new HashSet<(int Col, int Row)>();

        foreach (var playGroup in playGroups)
        {
            var pgMinCol = playGroup.Min(t => t.HasCoordinates ? t.Column : 0);
            var pgMaxCol = playGroup.Max(t => t.HasCoordinates ? t.Column : 0);
            var pgMinRow = playGroup.Min(t => t.HasCoordinates ? t.Row : 0);
            var pgMaxRow = playGroup.Max(t => t.HasCoordinates ? t.Row : 0);

            var textRow = pgMaxRow;
            var textRowPlayCols = playGroup
                .Where(t => (t.HasCoordinates ? t.Row : 0) == textRow)
                .Select(t => t.HasCoordinates ? t.Column : 0)
                .ToList();

            // Expand text strip horizontally across adjacent plugin tiles on textRow.
            var stripMinCol = textRowPlayCols.Min();
            while (coordLookup.TryGetValue((stripMinCol - 1, textRow), out _) &&
                   !claimedTextStripCells.Contains((stripMinCol - 1, textRow)))
            {
                stripMinCol--;
            }

            var stripMaxCol = textRowPlayCols.Max();
            while (coordLookup.TryGetValue((stripMaxCol + 1, textRow), out _) &&
                   !claimedTextStripCells.Contains((stripMaxCol + 1, textRow)))
            {
                stripMaxCol++;
            }

            var hasNonPlayNeighborOnTextRow = false;
            for (var c = stripMinCol; c <= stripMaxCol; c++)
            {
                claimedTextStripCells.Add((c, textRow));
                if (coordLookup.TryGetValue((c, textRow), out var stripTile))
                {
                    tilesWithBottomStrip.Add(stripTile.ContextId);
                    if (stripTile.Kind != LastWaveActionKind.PlayPause)
                    {
                        hasNonPlayNeighborOnTextRow = true;
                    }
                }
            }

            var pgRows = pgMaxRow - pgMinRow + 1;
            var useLargeTextStrip = pgRows >= 2 && !hasNonPlayNeighborOnTextRow;
            var stripHeight = useLargeTextStrip ? LargeTextStripHeight : CompactTextStripHeight;

            var pgRect = new SKRect(
                (pgMinCol - minCol) * TileSize,
                (pgMinRow - minRow) * TileSize,
                (pgMaxCol - minCol + 1) * TileSize,
                (pgMaxRow - minRow + 1) * TileSize);

            var stripRect = new SKRect(
                (stripMinCol - minCol) * TileSize,
                (textRow - minRow + 1) * TileSize - stripHeight,
                (stripMaxCol - minCol + 1) * TileSize,
                (textRow - minRow + 1) * TileSize);

            // Combined Play / Pause icon centered across the whole Play group above the text strip.
            var iconRegion = new SKRect(pgRect.Left, pgRect.Top, pgRect.Right, stripRect.Top);
            var symbolSize = useLargeTextStrip
                ? Math.Clamp(Math.Min(iconRegion.Width, iconRegion.Height) * 0.60f, 56f, 108f)
                : Math.Clamp(Math.Min(iconRegion.Width, iconRegion.Height) * 0.72f, 28f, 38f);
            var symbolRect = new SKRect(
                iconRegion.MidX - symbolSize / 2f,
                iconRegion.MidY - symbolSize / 2f,
                iconRegion.MidX + symbolSize / 2f,
                iconRegion.MidY + symbolSize / 2f);

            var iconColors = ResolveContrast(backgroundSnapshot, symbolRect, hasCover);
            var showPause = playbackState.IsRunning && playbackState.IsPlaying;
            DrawPlayPauseSymbol(canvas, iconRegion.MidX, iconRegion.MidY, symbolSize, showPause, iconColors);

            // Dynamic expanding song name, separate artist line, elapsed/total timer, and progress bar.
            DrawPlayTextAndProgress(
                canvas,
                backgroundSnapshot,
                pgRect,
                stripRect,
                useLargeTextStrip,
                playbackState,
                hasCover);
        }

        // Draw symbols for all other plugin action tiles (Prev, Next, Vol+, Vol-, Mute).
        foreach (var tile in cluster)
        {
            if (tile.Kind == LastWaveActionKind.PlayPause)
            {
                continue;
            }

            var col = tile.HasCoordinates ? tile.Column : 0;
            var row = tile.HasCoordinates ? tile.Row : 0;
            var tileRect = new SKRect(
                (col - minCol) * TileSize,
                (row - minRow) * TileSize,
                (col - minCol + 1) * TileSize,
                (row - minRow + 1) * TileSize);

            var hasExpandedBottomText = tilesWithBottomStrip.Contains(tile.ContextId);

            DrawControlTile(
                canvas,
                backgroundSnapshot,
                tile,
                tileRect,
                hasExpandedBottomText,
                audioStatus,
                hasCover);
        }

        return new RenderedCluster(bitmap, minCol, minRow, TileSize);
    }

    private static bool DrawClusterBackground(
        SKCanvas canvas,
        int width,
        int height,
        LastWavePlaybackState state)
    {
        if (state.IsRunning && state.HasActiveMedia && state.CoverBytes is { Length: > 0 })
        {
            using var coverImage = SKImage.FromEncodedData(state.CoverBytes);
            if (coverImage is not null && coverImage.Width > 0 && coverImage.Height > 0)
            {
                DrawAspectFill(canvas, coverImage, new SKRect(0, 0, width, height));
                return true;
            }
        }

        canvas.Clear(SKColors.Black);
        return false;
    }

    private static List<List<TileRegistration>> FindPlayGroups(
        IReadOnlyList<TileRegistration> cluster,
        Dictionary<(int Col, int Row), TileRegistration> coordLookup)
    {
        var groups = new List<List<TileRegistration>>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<TileRegistration>();

        foreach (var tile in cluster)
        {
            if (tile.Kind != LastWaveActionKind.PlayPause || !visited.Add(tile.ContextId))
            {
                continue;
            }

            if (!tile.HasCoordinates)
            {
                groups.Add([tile]);
                continue;
            }

            var group = new List<TileRegistration>();
            queue.Enqueue(tile);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                group.Add(current);

                ReadOnlySpan<(int Dc, int Dr)> neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];
                foreach (var (dc, dr) in neighbors)
                {
                    if (coordLookup.TryGetValue((current.Column + dc, current.Row + dr), out var neighbor) &&
                        neighbor.Kind == LastWaveActionKind.PlayPause &&
                        visited.Add(neighbor.ContextId))
                    {
                        queue.Enqueue(neighbor);
                    }
                }
            }

            groups.Add(group);
        }

        return groups;
    }

    private static void DrawPlayTextAndProgress(
        SKCanvas canvas,
        SKBitmap backgroundSnapshot,
        SKRect pgRect,
        SKRect stripRect,
        bool useLargeTextStrip,
        LastWavePlaybackState state,
        bool hasCover)
    {
        const float padX = 6f;
        var maxStripWidth = stripRect.Width - padX * 2f;

        if (!state.IsRunning || !state.HasActiveMedia)
        {
            var offlineColors = ResolveContrast(backgroundSnapshot, stripRect, hasCover);
            var appSize = useLargeTextStrip ? 46f : 30f;
            var statusSize = useLargeTextStrip ? 40f : 28f;

            using var appFont = new SKFont(BoldTypeface, appSize);
            using var statusFont = new SKFont(SemiBoldTypeface, statusSize);

            var appBaseline = useLargeTextStrip ? stripRect.Top + 56f : stripRect.Top + 36f;
            var statusBaseline = useLargeTextStrip ? stripRect.Top + 106f : stripRect.Top + 72f;

            DrawTextWithShadow(canvas, "LastWave", pgRect.MidX, appBaseline, SKTextAlign.Center, appFont, offlineColors);
            DrawTextWithShadow(canvas, "Offline", pgRect.MidX, statusBaseline, SKTextAlign.Center, statusFont, offlineColors);
            return;
        }

        var rawTitle = string.IsNullOrWhiteSpace(state.Title) ? "LastWave" : state.Title.Trim();
        var rawArtist = state.Artist?.Trim() ?? string.Empty;
        var hasArtist = !string.IsNullOrEmpty(rawArtist);

        var timeText = FormatPlaybackTime(state);
        var hasTime = !string.IsNullOrEmpty(timeText);

        float titleFontSize;
        float artistFontSize;
        float timeFontSize;
        float titleBaselineY;
        float artistBaselineY;
        float timeBaselineY;

        if (hasArtist && hasTime)
        {
            titleFontSize = useLargeTextStrip ? 42f : 28f;
            artistFontSize = useLargeTextStrip ? 34f : 23f;
            timeFontSize = useLargeTextStrip ? 42f : 30f;

            titleBaselineY = useLargeTextStrip ? stripRect.Top + 40f : stripRect.Top + 26f;
            artistBaselineY = useLargeTextStrip ? stripRect.Top + 80f : stripRect.Top + 53f;
            timeBaselineY = useLargeTextStrip ? stripRect.Bottom - 18f : stripRect.Bottom - 13f;
        }
        else if (hasArtist)
        {
            titleFontSize = useLargeTextStrip ? 48f : 32f;
            artistFontSize = useLargeTextStrip ? 38f : 26f;
            timeFontSize = 0f;

            titleBaselineY = useLargeTextStrip ? stripRect.Top + 58f : stripRect.Top + 38f;
            artistBaselineY = useLargeTextStrip ? stripRect.Top + 106f : stripRect.Top + 72f;
            timeBaselineY = 0f;
        }
        else if (hasTime)
        {
            titleFontSize = useLargeTextStrip ? 48f : 32f;
            artistFontSize = 0f;
            timeFontSize = useLargeTextStrip ? 46f : 32f;

            titleBaselineY = useLargeTextStrip ? stripRect.Top + 56f : stripRect.Top + 36f;
            artistBaselineY = 0f;
            timeBaselineY = useLargeTextStrip ? stripRect.Bottom - 20f : stripRect.Bottom - 14f;
        }
        else
        {
            titleFontSize = useLargeTextStrip ? 50f : 34f;
            artistFontSize = 0f;
            timeFontSize = 0f;

            titleBaselineY = useLargeTextStrip ? stripRect.Top + 82f : stripRect.Top + 58f;
            artistBaselineY = 0f;
            timeBaselineY = 0f;
        }

        // Line 1: Song Name
        using (var titleFont = new SKFont(BoldTypeface, titleFontSize))
        {
            var titleToDraw = TruncateToFit(rawTitle, titleFont, maxStripWidth);
            var titleWidth = titleFont.MeasureText(titleToDraw);
            var titleCenterX = ComputeDynamicTextCenterX(pgRect.MidX, titleWidth, stripRect.Left + padX, stripRect.Right - padX);
            var titleSampleRect = new SKRect(
                titleCenterX - titleWidth / 2f - 4f,
                titleBaselineY - titleFontSize,
                titleCenterX + titleWidth / 2f + 4f,
                titleBaselineY + 4f);

            var titleColors = ResolveContrast(backgroundSnapshot, titleSampleRect, hasCover);
            DrawTextWithShadow(canvas, titleToDraw, titleCenterX, titleBaselineY, SKTextAlign.Center, titleFont, titleColors);
        }

        // Line 2: Artist (separate line)
        if (hasArtist)
        {
            using var artistFont = new SKFont(SemiBoldTypeface, artistFontSize);
            var artistToDraw = TruncateToFit(rawArtist, artistFont, maxStripWidth);
            var artistWidth = artistFont.MeasureText(artistToDraw);
            var artistCenterX = ComputeDynamicTextCenterX(pgRect.MidX, artistWidth, stripRect.Left + padX, stripRect.Right - padX);
            var artistSampleRect = new SKRect(
                artistCenterX - artistWidth / 2f - 4f,
                artistBaselineY - artistFontSize,
                artistCenterX + artistWidth / 2f + 4f,
                artistBaselineY + 4f);

            var artistColors = ResolveContrast(backgroundSnapshot, artistSampleRect, hasCover);
            DrawTextWithShadow(canvas, artistToDraw, artistCenterX, artistBaselineY, SKTextAlign.Center, artistFont, artistColors);
        }

        // Line 3: Elapsed / Total Time + Progress Bar
        if (hasTime)
        {
            var fittedTime = timeText;
            using var timeFont = new SKFont(BoldTypeface, timeFontSize);
            if (timeFont.MeasureText(fittedTime) > maxStripWidth && fittedTime.Contains(" / ", StringComparison.Ordinal))
            {
                fittedTime = fittedTime.Replace(" / ", "/", StringComparison.Ordinal);
            }

            while (timeFont.Size > 18f && timeFont.MeasureText(fittedTime) > maxStripWidth)
            {
                timeFont.Size -= 1f;
            }

            var timeWidth = timeFont.MeasureText(fittedTime);
            var timeCenterX = ComputeDynamicTextCenterX(pgRect.MidX, timeWidth, stripRect.Left + padX, stripRect.Right - padX);
            var timeSampleRect = new SKRect(
                timeCenterX - timeWidth / 2f - 4f,
                timeBaselineY - timeFont.Size,
                timeCenterX + timeWidth / 2f + 4f,
                timeBaselineY + 3f);

            var timeColors = ResolveContrast(backgroundSnapshot, timeSampleRect, hasCover);
            DrawTextWithShadow(canvas, fittedTime, timeCenterX, timeBaselineY, SKTextAlign.Center, timeFont, timeColors);

            if (state.HasTimeline && state.Duration > TimeSpan.Zero)
            {
                DrawProgressBar(canvas, backgroundSnapshot, stripRect, state.Elapsed, state.Duration, hasCover, useLargeTextStrip ? 8f : 6f);
            }
        }
    }

    private static float ComputeDynamicTextCenterX(
        float preferredCenterX,
        float textWidth,
        float minLeft,
        float maxRight)
    {
        var half = textWidth / 2f;
        var left = preferredCenterX - half;
        var right = preferredCenterX + half;

        if (left < minLeft)
        {
            left = minLeft;
        }
        else if (right > maxRight)
        {
            left = Math.Max(minLeft, maxRight - textWidth);
        }

        return left + half;
    }

    private static void DrawProgressBar(
        SKCanvas canvas,
        SKBitmap backgroundSnapshot,
        SKRect stripRect,
        TimeSpan elapsed,
        TimeSpan duration,
        bool hasCover,
        float barHeight)
    {
        var barRect = new SKRect(stripRect.Left, stripRect.Bottom - barHeight, stripRect.Right, stripRect.Bottom);
        var colors = ResolveContrast(backgroundSnapshot, barRect, hasCover);
        var ratio = Math.Clamp((float)(elapsed.TotalSeconds / duration.TotalSeconds), 0f, 1f);

        using var trackPaint = new SKPaint { Color = colors.Track };
        canvas.DrawRect(barRect, trackPaint);

        if (ratio > 0f)
        {
            using var fillPaint = new SKPaint { Color = colors.Foreground };
            canvas.DrawRect(barRect.Left, barRect.Top, barRect.Width * ratio, barRect.Height, fillPaint);
        }
    }

    private static void DrawControlTile(
        SKCanvas canvas,
        SKBitmap backgroundSnapshot,
        TileRegistration tile,
        SKRect tileRect,
        bool hasExpandedBottomText,
        LastWaveAudioStatus audioStatus,
        bool hasCover)
    {
        var statusLabel = tile.Kind switch
        {
            LastWaveActionKind.Mute => !audioStatus.IsFound
                ? "Offline"
                : audioStatus.IsMuted
                    ? "MUTED"
                    : $"{audioStatus.VolumePercent}%",
            LastWaveActionKind.VolumeUp or LastWaveActionKind.VolumeDown => tile.TransientLabel,
            _ => null
        };

        var hasLabel = !string.IsNullOrEmpty(statusLabel);

        var symbolCenterX = tileRect.MidX;
        float symbolCenterY;
        float symbolSize;
        var labelCenterX = tileRect.MidX;
        float labelBaselineY = 0f;
        float labelFontSize = 24f;
        var maxLabelWidth = tileRect.Width - 8f;

        if (hasExpandedBottomText)
        {
            if (hasLabel)
            {
                // Side-by-side compact header in top 48px band so it never overlaps the 3-line text strip.
                symbolCenterX = tileRect.Left + 30f;
                symbolCenterY = tileRect.Top + 24f;
                symbolSize = 28f;
                labelCenterX = tileRect.Left + 94f;
                labelBaselineY = tileRect.Top + 34f;
                labelFontSize = 26f;
                maxLabelWidth = 86f;
            }
            else
            {
                symbolCenterY = tileRect.Top + 24f;
                symbolSize = 34f;
            }
        }
        else if (hasLabel)
        {
            symbolCenterY = tileRect.Top + 42f;
            symbolSize = 44f;
            labelBaselineY = tileRect.Top + 126f;
            labelFontSize = 36f;
        }
        else
        {
            symbolCenterY = tileRect.MidY;
            symbolSize = 58f;
        }

        var symbolRect = new SKRect(
            symbolCenterX - symbolSize / 2f,
            symbolCenterY - symbolSize / 2f,
            symbolCenterX + symbolSize / 2f,
            symbolCenterY + symbolSize / 2f);

        var iconColors = ResolveContrast(backgroundSnapshot, symbolRect, hasCover);

        switch (tile.Kind)
        {
            case LastWaveActionKind.Previous:
                DrawSkipSymbol(canvas, symbolCenterX, symbolCenterY, symbolSize, isNext: false, iconColors);
                break;

            case LastWaveActionKind.Next:
                DrawSkipSymbol(canvas, symbolCenterX, symbolCenterY, symbolSize, isNext: true, iconColors);
                break;

            case LastWaveActionKind.VolumeUp:
                DrawVolumeStepSymbol(canvas, symbolCenterX, symbolCenterY, symbolSize, isUp: true, iconColors);
                break;

            case LastWaveActionKind.VolumeDown:
                DrawVolumeStepSymbol(canvas, symbolCenterX, symbolCenterY, symbolSize, isUp: false, iconColors);
                break;

            case LastWaveActionKind.Mute:
                DrawMuteSymbol(
                    canvas,
                    symbolCenterX,
                    symbolCenterY,
                    symbolSize,
                    isMuted: !audioStatus.IsFound || audioStatus.IsMuted,
                    iconColors);
                break;
        }

        if (hasLabel && statusLabel is not null)
        {
            using var labelFont = new SKFont(BoldTypeface, labelFontSize);
            while (labelFont.Size > 15f && labelFont.MeasureText(statusLabel) > maxLabelWidth)
            {
                labelFont.Size -= 1f;
            }

            var textWidth = labelFont.MeasureText(statusLabel);
            var labelSampleRect = new SKRect(
                labelCenterX - textWidth / 2f - 4f,
                labelBaselineY - labelFont.Size,
                labelCenterX + textWidth / 2f + 4f,
                labelBaselineY + 4f);

            var labelColors = ResolveContrast(backgroundSnapshot, labelSampleRect, hasCover);
            DrawTextWithShadow(
                canvas,
                statusLabel,
                labelCenterX,
                labelBaselineY,
                SKTextAlign.Center,
                labelFont,
                labelColors);
        }
    }

    private static void DrawPlayPauseSymbol(
        SKCanvas canvas,
        float cx,
        float cy,
        float size,
        bool showPause,
        ContrastColors colors)
    {
        if (showPause)
        {
            var barH = size * 0.84f;
            var barW = size * 0.27f;
            var gap = size * 0.22f;
            var corner = Math.Max(3f, size * 0.06f);
            var top = cy - barH / 2f;

            var leftBar = new SKRect(cx - gap / 2f - barW, top, cx - gap / 2f, top + barH);
            var rightBar = new SKRect(cx + gap / 2f, top, cx + gap / 2f + barW, top + barH);

            DrawShadowed(canvas, colors, paint =>
            {
                canvas.DrawRoundRect(leftBar, corner, corner, paint);
                canvas.DrawRoundRect(rightBar, corner, corner, paint);
            });
        }
        else
        {
            var h = size * 0.88f;
            var w = size * 0.78f;
            var opticalOffsetX = size * 0.07f;

            using var path = new SKPath();
            path.MoveTo(cx - w / 2f + opticalOffsetX, cy - h / 2f);
            path.LineTo(cx + w / 2f + opticalOffsetX, cy);
            path.LineTo(cx - w / 2f + opticalOffsetX, cy + h / 2f);
            path.Close();

            DrawShadowed(canvas, colors, paint => canvas.DrawPath(path, paint));
        }
    }

    private static void DrawSkipSymbol(
        SKCanvas canvas,
        float cx,
        float cy,
        float size,
        bool isNext,
        ContrastColors colors)
    {
        var h = size * 0.74f;
        var triW = size * 0.50f;
        var barW = size * 0.16f;
        var gap = size * 0.07f;
        var totalW = triW + gap + barW;
        var left = cx - totalW / 2f;
        var top = cy - h / 2f;
        var corner = Math.Max(2f, size * 0.04f);

        using var tri = new SKPath();
        SKRect barRect;

        if (isNext)
        {
            tri.MoveTo(left, top);
            tri.LineTo(left + triW, cy);
            tri.LineTo(left, top + h);
            tri.Close();

            barRect = new SKRect(left + triW + gap, top, left + totalW, top + h);
        }
        else
        {
            barRect = new SKRect(left, top, left + barW, top + h);

            var triRight = left + totalW;
            var triLeft = left + barW + gap;
            tri.MoveTo(triRight, top);
            tri.LineTo(triLeft, cy);
            tri.LineTo(triRight, top + h);
            tri.Close();
        }

        DrawShadowed(canvas, colors, paint =>
        {
            canvas.DrawPath(tri, paint);
            canvas.DrawRoundRect(barRect, corner, corner, paint);
        });
    }

    private static void DrawVolumeStepSymbol(
        SKCanvas canvas,
        float cx,
        float cy,
        float size,
        bool isUp,
        ContrastColors colors)
    {
        var left = cx - size * 0.48f;
        var speakerW = size * 0.48f;
        var speakerH = size * 0.72f;

        using var speaker = CreateSpeakerPath(left, cy, speakerW, speakerH);

        var signCx = cx + size * 0.25f;
        var signArm = size * 0.34f;
        var stroke = Math.Max(4f, size * 0.10f);
        var r = stroke / 2f;

        var horiz = new SKRect(
            signCx - signArm / 2f,
            cy - stroke / 2f,
            signCx + signArm / 2f,
            cy + stroke / 2f);

        var vert = new SKRect(
            signCx - stroke / 2f,
            cy - signArm / 2f,
            signCx + stroke / 2f,
            cy + signArm / 2f);

        DrawShadowed(canvas, colors, paint =>
        {
            canvas.DrawPath(speaker, paint);
            canvas.DrawRoundRect(horiz, r, r, paint);
            if (isUp)
            {
                canvas.DrawRoundRect(vert, r, r, paint);
            }
        });
    }

    private static void DrawMuteSymbol(
        SKCanvas canvas,
        float cx,
        float cy,
        float size,
        bool isMuted,
        ContrastColors colors)
    {
        var left = cx - size * 0.48f;
        var speakerW = size * 0.48f;
        var speakerH = size * 0.72f;

        using var speaker = CreateSpeakerPath(left, cy, speakerW, speakerH);
        DrawShadowed(canvas, colors, paint => canvas.DrawPath(speaker, paint));

        var stroke = Math.Max(3.5f, size * 0.09f);

        if (isMuted)
        {
            var xCx = cx + size * 0.25f;
            var half = size * 0.16f;

            DrawShadowedStroke(canvas, colors, stroke, paint =>
            {
                canvas.DrawLine(xCx - half, cy - half, xCx + half, cy + half, paint);
                canvas.DrawLine(xCx + half, cy - half, xCx - half, cy + half, paint);
            });
        }
        else
        {
            var arcOriginX = left + speakerW * 0.88f;
            var innerR = size * 0.22f;
            var outerR = size * 0.37f;

            var innerRect = new SKRect(arcOriginX - innerR, cy - innerR, arcOriginX + innerR, cy + innerR);
            var outerRect = new SKRect(arcOriginX - outerR, cy - outerR, arcOriginX + outerR, cy + outerR);

            DrawShadowedStroke(canvas, colors, stroke, paint =>
            {
                canvas.DrawArc(innerRect, -45f, 90f, false, paint);
                canvas.DrawArc(outerRect, -45f, 90f, false, paint);
            });
        }
    }

    private static SKPath CreateSpeakerPath(float left, float cy, float width, float height)
    {
        var boxW = width * 0.42f;
        var boxH = height * 0.44f;

        var path = new SKPath();
        path.MoveTo(left, cy - boxH / 2f);
        path.LineTo(left + boxW, cy - boxH / 2f);
        path.LineTo(left + width, cy - height / 2f);
        path.LineTo(left + width, cy + height / 2f);
        path.LineTo(left + boxW, cy + boxH / 2f);
        path.LineTo(left, cy + boxH / 2f);
        path.Close();
        return path;
    }

    private static void DrawShadowed(SKCanvas canvas, ContrastColors colors, Action<SKPaint> draw)
    {
        using var shadowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.2f);
        using var shadowPaint = new SKPaint
        {
            Color = colors.Shadow,
            IsAntialias = true,
            MaskFilter = shadowFilter
        };

        canvas.Save();
        canvas.Translate(0f, 1.5f);
        draw(shadowPaint);
        canvas.Restore();

        using var fgPaint = new SKPaint
        {
            Color = colors.Foreground,
            IsAntialias = true
        };
        draw(fgPaint);
    }

    private static void DrawShadowedStroke(
        SKCanvas canvas,
        ContrastColors colors,
        float strokeWidth,
        Action<SKPaint> draw)
    {
        using var shadowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.2f);
        using var shadowPaint = new SKPaint
        {
            Color = colors.Shadow,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth + 1f,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
            MaskFilter = shadowFilter
        };

        canvas.Save();
        canvas.Translate(0f, 1.5f);
        draw(shadowPaint);
        canvas.Restore();

        using var fgPaint = new SKPaint
        {
            Color = colors.Foreground,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true
        };
        draw(fgPaint);
    }

    private static void DrawTextWithShadow(
        SKCanvas canvas,
        string text,
        float x,
        float baselineY,
        SKTextAlign align,
        SKFont font,
        ContrastColors colors)
    {
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.4f);
        using var shadowPaint = new SKPaint
        {
            Color = colors.Shadow,
            IsAntialias = true,
            MaskFilter = blur
        };
        canvas.DrawText(text, x, baselineY + 1.5f, align, font, shadowPaint);

        using var fgPaint = new SKPaint
        {
            Color = colors.Foreground,
            IsAntialias = true
        };
        canvas.DrawText(text, x, baselineY, align, font, fgPaint);
    }

    private static ContrastColors ResolveContrast(SKBitmap background, SKRect region, bool hasCover)
    {
        if (!hasCover)
        {
            return new ContrastColors(
                Foreground: SKColors.White,
                Shadow: new SKColor(0, 0, 0, 180),
                Track: new SKColor(255, 255, 255, 70),
                IsDarkOnLight: false);
        }

        var luminance = ComputeRegionLuminance(background, region);
        if (luminance > BrightLuminanceThreshold)
        {
            return new ContrastColors(
                Foreground: SKColors.Black,
                Shadow: new SKColor(255, 255, 255, 195),
                Track: new SKColor(0, 0, 0, 75),
                IsDarkOnLight: true);
        }

        return new ContrastColors(
            Foreground: SKColors.White,
            Shadow: new SKColor(0, 0, 0, 215),
            Track: new SKColor(255, 255, 255, 85),
            IsDarkOnLight: false);
    }

    private static float ComputeRegionLuminance(SKBitmap bitmap, SKRect region)
    {
        var left = Math.Clamp((int)Math.Floor(region.Left), 0, Math.Max(0, bitmap.Width - 1));
        var top = Math.Clamp((int)Math.Floor(region.Top), 0, Math.Max(0, bitmap.Height - 1));
        var right = Math.Clamp((int)Math.Ceiling(region.Right), left + 1, bitmap.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(region.Bottom), top + 1, bitmap.Height);

        var span = bitmap.GetPixelSpan();
        var rowBytes = bitmap.RowBytes;
        const int step = 3;

        double totalLuminance = 0;
        long samples = 0;

        for (var y = top; y < bottom; y += step)
        {
            var rowOffset = y * rowBytes;
            for (var x = left; x < right; x += step)
            {
                var idx = rowOffset + x * 4;
                if (idx + 2 >= span.Length)
                {
                    continue;
                }

                // Rgba8888 layout: R, G, B, A.
                var r = span[idx];
                var g = span[idx + 1];
                var b = span[idx + 2];

                totalLuminance += (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                samples++;
            }
        }

        return samples > 0 ? (float)(totalLuminance / samples) : 0f;
    }

    private static void DrawAspectFill(SKCanvas canvas, SKImage image, SKRect dest)
    {
        var imageRatio = (float)image.Width / image.Height;
        var destRatio = dest.Width / dest.Height;

        SKRect src;
        if (imageRatio > destRatio)
        {
            var cropWidth = image.Height * destRatio;
            var offsetX = (image.Width - cropWidth) / 2f;
            src = new SKRect(offsetX, 0, offsetX + cropWidth, image.Height);
        }
        else
        {
            var cropHeight = image.Width / destRatio;
            var offsetY = (image.Height - cropHeight) / 2f;
            src = new SKRect(0, offsetY, image.Width, offsetY + cropHeight);
        }

        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image, src, dest, HighQualitySampling, paint);
    }

    private static string TruncateToFit(string text, SKFont font, float maxWidth)
    {
        if (font.MeasureText(text) <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "…";
        var length = text.Length;
        while (length > 1)
        {
            length--;
            var candidate = $"{text[..length].TrimEnd()}{ellipsis}";
            if (font.MeasureText(candidate) <= maxWidth)
            {
                return candidate;
            }
        }

        return ellipsis;
    }

    private static string FormatPlaybackTime(LastWavePlaybackState state)
    {
        if (state.HasTimeline && state.Duration > TimeSpan.Zero)
        {
            var useHours = state.Duration.TotalHours >= 1 || state.Elapsed.TotalHours >= 1;
            return $"{FormatTimeSpan(state.Elapsed, useHours)} / {FormatTimeSpan(state.Duration, useHours)}";
        }

        if (state.Elapsed > TimeSpan.Zero)
        {
            return FormatTimeSpan(state.Elapsed, state.Elapsed.TotalHours >= 1);
        }

        return string.Empty;
    }

    private static string FormatTimeSpan(TimeSpan time, bool includeHours)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        return includeHours
            ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:D2}";
    }
}
