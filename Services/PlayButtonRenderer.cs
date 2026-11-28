using SkiaSharp;

namespace LastWaveStreamDeck.Services;

public static class PlayButtonRenderer
{
    private const int CanvasSize = 144;
    private const float HorizontalPadding = 6f;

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

    public static SKBitmap Render(
        LastWavePlaybackState state,
        byte[]? customPlayIconBytes,
        byte[]? customPauseIconBytes,
        int iconScalePercent)
    {
        var bitmap = new SKBitmap(CanvasSize, CanvasSize, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        DrawBackground(canvas, state);
        DrawBottomScrim(canvas);

        var clampedScale = Math.Clamp(iconScalePercent, 25, 75);
        var overlayIconBytes = state.IsRunning && state.IsPlaying
            ? customPauseIconBytes
            : customPlayIconBytes;

        DrawPlayPauseOverlay(
            canvas,
            showPauseState: state.IsRunning && state.IsPlaying,
            customIconBytes: overlayIconBytes,
            iconScalePercent: clampedScale);

        if (!state.IsRunning)
        {
            DrawOfflineLabels(canvas);
            return bitmap;
        }

        DrawPlaybackInfo(canvas, state);
        return bitmap;
    }

    private static void DrawBackground(SKCanvas canvas, LastWavePlaybackState state)
    {
        if (state.IsRunning && state.CoverBytes is { Length: > 0 })
        {
            using var coverImage = SKImage.FromEncodedData(state.CoverBytes);
            if (coverImage is not null && coverImage.Width > 0 && coverImage.Height > 0)
            {
                DrawAspectFill(canvas, coverImage, new SKRect(0, 0, CanvasSize, CanvasSize));

                // Subtle darkening so icons and text remain readable on bright covers.
                using var dimPaint = new SKPaint { Color = new SKColor(0, 0, 0, 50) };
                canvas.DrawRect(0, 0, CanvasSize, CanvasSize, dimPaint);
                return;
            }
        }

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(CanvasSize, CanvasSize),
            [new SKColor(16, 24, 48), new SKColor(34, 18, 66)],
            [0f, 1f],
            SKShaderTileMode.Clamp);

        using var bgPaint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, CanvasSize, CanvasSize, bgPaint);
    }

    private static void DrawBottomScrim(SKCanvas canvas)
    {
        using var scrimShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 62),
            new SKPoint(0, CanvasSize),
            [
                new SKColor(0, 0, 0, 0),
                new SKColor(0, 0, 0, 175),
                new SKColor(0, 0, 0, 238)
            ],
            [0f, 0.48f, 1f],
            SKShaderTileMode.Clamp);

        using var scrimPaint = new SKPaint { Shader = scrimShader };
        canvas.DrawRect(0, 62, CanvasSize, CanvasSize - 62, scrimPaint);
    }

    private static void DrawPlayPauseOverlay(
        SKCanvas canvas,
        bool showPauseState,
        byte[]? customIconBytes,
        int iconScalePercent)
    {
        const float centerX = CanvasSize / 2f;
        const float centerY = 44f;

        var boxSize = CanvasSize * (iconScalePercent / 100f);

        if (customIconBytes is { Length: > 0 })
        {
            using var iconImage = SKImage.FromEncodedData(customIconBytes);
            if (iconImage is not null && iconImage.Width > 0 && iconImage.Height > 0)
            {
                // Soft radial halo so both light and dark custom icons pop over album art.
                var haloRadius = Math.Min(boxSize * 0.62f, 52f);
                using var haloShader = SKShader.CreateRadialGradient(
                    new SKPoint(centerX, centerY),
                    haloRadius,
                    [new SKColor(0, 0, 0, 140), new SKColor(0, 0, 0, 0)],
                    [0.35f, 1f],
                    SKShaderTileMode.Clamp);

                using var haloPaint = new SKPaint { Shader = haloShader, IsAntialias = true };
                canvas.DrawCircle(centerX, centerY, haloRadius, haloPaint);

                var destBox = new SKRect(
                    centerX - boxSize / 2f,
                    centerY - boxSize / 2f,
                    centerX + boxSize / 2f,
                    centerY + boxSize / 2f);

                DrawAspectFit(canvas, iconImage, destBox);
                return;
            }
        }

        // Clean built-in vector Play / Pause badge when no custom icon is configured.
        var badgeRadius = Math.Clamp(boxSize * 0.44f, 18f, 34f);

        using var badgeFill = new SKPaint
        {
            Color = new SKColor(0, 0, 0, 135),
            IsAntialias = true
        };
        canvas.DrawCircle(centerX, centerY, badgeRadius, badgeFill);

        using var badgeStroke = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 95),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2f,
            IsAntialias = true
        };
        canvas.DrawCircle(centerX, centerY, badgeRadius, badgeStroke);

        using var glyphPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true
        };

        if (showPauseState)
        {
            var barHeight = badgeRadius * 0.92f;
            var barWidth = badgeRadius * 0.28f;
            var barGap = badgeRadius * 0.24f;
            var top = centerY - barHeight / 2f;

            var leftBar = new SKRect(
                centerX - barGap / 2f - barWidth,
                top,
                centerX - barGap / 2f,
                top + barHeight);

            var rightBar = new SKRect(
                centerX + barGap / 2f,
                top,
                centerX + barGap / 2f + barWidth,
                top + barHeight);

            canvas.DrawRoundRect(leftBar, 3f, 3f, glyphPaint);
            canvas.DrawRoundRect(rightBar, 3f, 3f, glyphPaint);
        }
        else
        {
            var triHeight = badgeRadius * 0.96f;
            var triWidth = badgeRadius * 0.84f;
            var offsetX = badgeRadius * 0.10f; // Optical centering for a triangle.

            using var path = new SKPath();
            path.MoveTo(centerX - triWidth / 2f + offsetX, centerY - triHeight / 2f);
            path.LineTo(centerX + triWidth / 2f + offsetX, centerY);
            path.LineTo(centerX - triWidth / 2f + offsetX, centerY + triHeight / 2f);
            path.Close();

            canvas.DrawPath(path, glyphPaint);
        }
    }

    private static void DrawOfflineLabels(SKCanvas canvas)
    {
        using var titleFont = new SKFont(BoldTypeface, 18f);
        using var statusFont = new SKFont(SemiBoldTypeface, 17f);

        DrawCenteredTextWithShadow(canvas, "LastWave", CanvasSize / 2f, 105f, titleFont, SKColors.White);
        DrawCenteredTextWithShadow(canvas, "Offline", CanvasSize / 2f, 128f, statusFont, new SKColor(176, 190, 212));
    }

    private static void DrawPlaybackInfo(SKCanvas canvas, LastWavePlaybackState state)
    {
        var maxTextWidth = CanvasSize - (HorizontalPadding * 2f);
        var titleText = string.IsNullOrWhiteSpace(state.Title) ? "LastWave" : state.Title.Trim();

        var timeText = FormatPlaybackTime(state);

        if (!string.IsNullOrEmpty(timeText))
        {
            using var titleFont = new SKFont(SemiBoldTypeface, 16f);
            var truncatedTitle = TruncateToFit(titleText, titleFont, maxTextWidth);
            DrawCenteredTextWithShadow(
                canvas,
                truncatedTitle,
                CanvasSize / 2f,
                102f,
                titleFont,
                new SKColor(232, 238, 248));

            DrawFittedTimeText(canvas, timeText, CanvasSize / 2f, 127f, maxTextWidth);

            if (state.HasTimeline && state.Duration > TimeSpan.Zero)
            {
                DrawProgressBar(canvas, state.Elapsed, state.Duration);
            }
        }
        else
        {
            using var titleFont = new SKFont(BoldTypeface, 18f);
            var truncatedTitle = TruncateToFit(titleText, titleFont, maxTextWidth);
            DrawCenteredTextWithShadow(
                canvas,
                truncatedTitle,
                CanvasSize / 2f,
                122f,
                titleFont,
                SKColors.White);
        }
    }

    private static void DrawFittedTimeText(
        SKCanvas canvas,
        string timeText,
        float centerX,
        float baselineY,
        float maxWidth)
    {
        var candidateText = timeText;
        var fontSize = 21f;

        using var probeFont = new SKFont(BoldTypeface, fontSize);
        if (probeFont.MeasureText(candidateText) > maxWidth && candidateText.Contains(" / ", StringComparison.Ordinal))
        {
            candidateText = candidateText.Replace(" / ", "/", StringComparison.Ordinal);
        }

        while (fontSize > 13f)
        {
            probeFont.Size = fontSize;
            if (probeFont.MeasureText(candidateText) <= maxWidth)
            {
                break;
            }

            fontSize -= 1f;
        }

        DrawCenteredTextWithShadow(canvas, candidateText, centerX, baselineY, probeFont, SKColors.White);
    }

    private static void DrawProgressBar(SKCanvas canvas, TimeSpan elapsed, TimeSpan duration)
    {
        const float barHeight = 6f;
        const float barY = CanvasSize - barHeight;

        var ratio = Math.Clamp((float)(elapsed.TotalSeconds / duration.TotalSeconds), 0f, 1f);

        using var trackPaint = new SKPaint { Color = new SKColor(255, 255, 255, 55) };
        canvas.DrawRect(0, barY, CanvasSize, barHeight, trackPaint);

        if (ratio > 0f)
        {
            using var fillPaint = new SKPaint { Color = new SKColor(72, 219, 251) };
            canvas.DrawRect(0, barY, CanvasSize * ratio, barHeight, fillPaint);
        }
    }

    private static void DrawCenteredTextWithShadow(
        SKCanvas canvas,
        string text,
        float centerX,
        float baselineY,
        SKFont font,
        SKColor color)
    {
        using var shadowPaint = new SKPaint
        {
            Color = new SKColor(0, 0, 0, 210),
            IsAntialias = true
        };
        canvas.DrawText(text, centerX + 1f, baselineY + 1.5f, SKTextAlign.Center, font, shadowPaint);

        using var textPaint = new SKPaint
        {
            Color = color,
            IsAntialias = true
        };
        canvas.DrawText(text, centerX, baselineY, SKTextAlign.Center, font, textPaint);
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

    private static void DrawAspectFit(SKCanvas canvas, SKImage image, SKRect bounds)
    {
        var scale = Math.Min(bounds.Width / image.Width, bounds.Height / image.Height);
        var targetWidth = image.Width * scale;
        var targetHeight = image.Height * scale;

        var left = bounds.MidX - targetWidth / 2f;
        var top = bounds.MidY - targetHeight / 2f;
        var dest = new SKRect(left, top, left + targetWidth, top + targetHeight);
        var src = new SKRect(0, 0, image.Width, image.Height);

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
