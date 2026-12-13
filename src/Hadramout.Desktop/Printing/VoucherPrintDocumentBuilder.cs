using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using Hadramout.Core;

namespace Hadramout.Desktop.Printing;

public enum PrintPaperPreset
{
    A4 = 1,
    A5 = 2,
    Thermal58Mm = 3,
    Thermal80Mm = 4,
    Custom = 5
}

public sealed record PrintableVoucherCard(
    string NetworkName,
    string PlanName,
    string Username,
    string? Password,
    string PriceText,
    string? ValidityText,
    string? DataQuotaText,
    string? SerialNumber,
    string? QrPayload,
    Guid? VoucherId = null,
    bool IsConfirmedOnRouter = false,
    bool IsPreviewSample = false,
    VoucherUsageState UsageState = VoucherUsageState.Unknown,
    VoucherPrintState PrintState = VoucherPrintState.NotPrinted);

public sealed record PrintSheetSpec(
    PrintPaperPreset PaperPreset,
    double CustomWidthMm,
    double CustomHeightMm,
    bool Landscape,
    int Columns,
    int Rows,
    double MarginMm,
    double SpacingMm);

/// <summary>
/// Builds millimeter-accurate native WPF FixedDocuments for voucher sheets (A4, A5, 58mm/80mm thermal, custom)
/// with vector QR code rendering, Arabic RTL labels, and English digits.
/// Enforces fail-closed operational print guards: unconfirmed, expired, depleted, or disabled vouchers are rejected;
/// preview samples are strictly separated, watermarked as non-sellable, and stripped of passwords/QR secrets.
/// </summary>
public static class VoucherPrintDocumentBuilder
{
    private const double DipPerMillimeter = 96.0 / 25.4;
    public const string PreviewSampleWatermark = "نموذج معاينة — غير صالح للبيع";

    public static Size ResolvePaperSizeMm(PrintSheetSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        (double w, double h) = spec.PaperPreset switch
        {
            PrintPaperPreset.A4 => (210.0, 297.0),
            PrintPaperPreset.A5 => (148.0, 210.0),
            PrintPaperPreset.Thermal58Mm => (58.0, 90.0),
            PrintPaperPreset.Thermal80Mm => (80.0, 110.0),
            PrintPaperPreset.Custom => (spec.CustomWidthMm, spec.CustomHeightMm),
            _ => throw new ArgumentOutOfRangeException(nameof(spec))
        };

        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 40.0 || h < 40.0 || w > 600.0 || h > 1000.0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Paper dimensions are outside safe printable bounds.");
        }

        return spec.Landscape ? new Size(h, w) : new Size(w, h);
    }

    public static void ValidateCardsForBuild(
        IReadOnlyList<PrintableVoucherCard> cards,
        bool allowReprint = false)
    {
        ArgumentNullException.ThrowIfNull(cards);

        if (cards.Count == 0)
        {
            throw new ArgumentException("At least one voucher card is required for printing.", nameof(cards));
        }

        bool hasPreview = false;
        bool hasOperational = false;

        foreach (PrintableVoucherCard card in cards)
        {
            ArgumentNullException.ThrowIfNull(card);

            if (card.IsPreviewSample)
            {
                hasPreview = true;
                if (!string.IsNullOrWhiteSpace(card.Password) || !string.IsNullOrWhiteSpace(card.QrPayload))
                {
                    throw new InvalidOperationException(
                        "Preview sample cards must never contain passwords or live QR login payloads.");
                }

                continue;
            }

            hasOperational = true;

            if (!card.VoucherId.HasValue || card.VoucherId.Value == Guid.Empty)
            {
                throw new InvalidOperationException(
                    "Operational voucher card must reference a persisted local voucher ID.");
            }

            if (!card.IsConfirmedOnRouter)
            {
                throw new InvalidOperationException(
                    $"Voucher '{card.Username}' is not confirmed on the target router and cannot be printed operationally.");
            }

            if (card.UsageState is not (VoucherUsageState.Unused or VoucherUsageState.Active))
            {
                throw new InvalidOperationException(
                    $"Voucher '{card.Username}' has usage state '{card.UsageState}' and cannot be printed as an operational card.");
            }

            if (card.PrintState is VoucherPrintState.Printed or VoucherPrintState.Reprinted && !allowReprint)
            {
                throw new UnauthorizedAccessException(
                    $"Voucher '{card.Username}' was already printed; explicit reprint authorization is required.");
            }
        }

        if (hasPreview && hasOperational)
        {
            throw new InvalidOperationException(
                "Cannot mix preview sample cards and operational vouchers in the same print document.");
        }
    }

    public static FixedDocument BuildDocument(
        IReadOnlyList<PrintableVoucherCard> cards,
        PrintSheetSpec spec,
        bool allowReprint = false)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(spec);
        ValidateCardsForBuild(cards, allowReprint);

        if (spec.Columns < 1 || spec.Rows < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Columns and rows must be at least 1.");
        }

        if (!double.IsFinite(spec.MarginMm) || !double.IsFinite(spec.SpacingMm) || spec.MarginMm < 0 || spec.SpacingMm < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "Margins and spacing cannot be negative.");
        }

        Size paperMm = ResolvePaperSizeMm(spec);
        double usableWidthMm = paperMm.Width - (2.0 * spec.MarginMm) - ((spec.Columns - 1) * spec.SpacingMm);
        double usableHeightMm = paperMm.Height - (2.0 * spec.MarginMm) - ((spec.Rows - 1) * spec.SpacingMm);

        if (usableWidthMm <= 10.0 || usableHeightMm <= 10.0)
        {
            throw new InvalidOperationException("Configured margins and grid exceed the printable paper dimensions.");
        }

        double cardWidthDip = (usableWidthMm / spec.Columns) * DipPerMillimeter;
        double cardHeightDip = (usableHeightMm / spec.Rows) * DipPerMillimeter;
        double pageWidthDip = paperMm.Width * DipPerMillimeter;
        double pageHeightDip = paperMm.Height * DipPerMillimeter;
        double marginDip = spec.MarginMm * DipPerMillimeter;
        double spacingDip = spec.SpacingMm * DipPerMillimeter;

        int perPage = checked(spec.Columns * spec.Rows);
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = new Size(pageWidthDip, pageHeightDip);

        for (int offset = 0; offset < cards.Count; offset += perPage)
        {
            var page = new FixedPage
            {
                Width = pageWidthDip,
                Height = pageHeightDip,
                Background = Brushes.White
            };

            var canvas = new Canvas
            {
                Width = pageWidthDip,
                Height = pageHeightDip
            };

            int pageCount = Math.Min(perPage, cards.Count - offset);
            for (int i = 0; i < pageCount; i++)
            {
                int row = i / spec.Columns;
                int col = i % spec.Columns;

                double left = marginDip + col * (cardWidthDip + spacingDip);
                double top = marginDip + row * (cardHeightDip + spacingDip);

                UIElement cardVisual = BuildCardVisual(cards[offset + i], cardWidthDip, cardHeightDip);
                Canvas.SetLeft(cardVisual, left);
                Canvas.SetTop(cardVisual, top);
                canvas.Children.Add(cardVisual);
            }

            page.Children.Add(canvas);
            page.Measure(new Size(pageWidthDip, pageHeightDip));
            page.Arrange(new Rect(new Point(0, 0), new Size(pageWidthDip, pageHeightDip)));
            page.UpdateLayout();

            var content = new PageContent();
            ((IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }

        return document;
    }

    public static DrawingImage RenderQrVectorImage(QrCodeMatrix matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);

        int quiet = matrix.QuietZoneModules;
        int total = matrix.Size + (quiet * 2);

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            Brushes.White,
            pen: null,
            new RectangleGeometry(new Rect(0, 0, total, total))));

        var darkGeometry = new GeometryGroup();
        for (int r = 0; r < matrix.Size; r++)
        {
            for (int c = 0; c < matrix.Size; c++)
            {
                if (matrix.IsDark(r, c))
                {
                    darkGeometry.Children.Add(new RectangleGeometry(new Rect(c + quiet, r + quiet, 1, 1)));
                }
            }
        }

        darkGeometry.Freeze();
        group.Children.Add(new GeometryDrawing(Brushes.Black, pen: null, darkGeometry));
        group.Freeze();

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Border BuildCardVisual(PrintableVoucherCard card, double widthDip, double heightDip)
    {
        var border = new Border
        {
            Width = widthDip,
            Height = heightDip,
            BorderBrush = card.IsPreviewSample
                ? new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09))
                : new SolidColorBrush(Color.FromRgb(0x12, 0x3B, 0x6E)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Background = Brushes.White,
            Padding = new Thickness(6),
            ClipToBounds = true,
            FlowDirection = FlowDirection.RightToLeft
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bool hasQr = !card.IsPreviewSample && !string.IsNullOrWhiteSpace(card.QrPayload);
        if (hasQr)
        {
            double qrSize = Math.Clamp(Math.Min(widthDip * 0.34, heightDip * 0.72), 36, 96);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(qrSize + 6) });
            QrCodeMatrix matrix = QrCodeMatrix.Encode(card.QrPayload!);
            var qrImage = new Image
            {
                Source = RenderQrVectorImage(matrix),
                Width = qrSize,
                Height = qrSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetColumn(qrImage, 1);
            grid.Children.Add(qrImage);
        }

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        if (card.IsPreviewSample)
        {
            stack.Children.Add(new TextBlock
            {
                Text = PreviewSampleWatermark,
                FontWeight = FontWeights.Bold,
                FontSize = 8,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)),
                Margin = new Thickness(0, 0, 0, 2),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        stack.Children.Add(new TextBlock
        {
            Text = card.NetworkName,
            FontWeight = FontWeights.Bold,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x07, 0x1F, 0x46)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        stack.Children.Add(new TextBlock
        {
            Text = $"{card.PlanName} — {card.PriceText}",
            FontSize = 9,
            Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x5A, 0x9A)),
            Margin = new Thickness(0, 1, 0, 3),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        stack.Children.Add(new TextBlock
        {
            Text = card.IsPreviewSample ? "SAMPLE-0000" : card.Username,
            FlowDirection = FlowDirection.LeftToRight,
            HorizontalAlignment = HorizontalAlignment.Right,
            FontWeight = FontWeights.Bold,
            FontSize = 11.5,
            Foreground = Brushes.Black
        });

        if (!card.IsPreviewSample && !string.IsNullOrWhiteSpace(card.Password))
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"كلمة المرور: {card.Password}",
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0x26, 0x4A))
            });
        }

        string details = string.Join(" | ",
            new[] { card.DataQuotaText, card.ValidityText, card.SerialNumber }
                .Where(s => !string.IsNullOrWhiteSpace(s)));

        if (!string.IsNullOrEmpty(details))
        {
            stack.Children.Add(new TextBlock
            {
                Text = details.ToString(CultureInfo.InvariantCulture),
                FontSize = 8,
                Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0x52, 0x79)),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        Grid.SetColumn(stack, 0);
        grid.Children.Add(stack);
        border.Child = grid;
        return border;
    }
}
