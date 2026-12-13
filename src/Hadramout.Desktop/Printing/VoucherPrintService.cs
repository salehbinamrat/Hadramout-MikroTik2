using System.Windows.Controls;
using System.Windows.Documents;
using Hadramout.Core;

namespace Hadramout.Desktop.Printing;

public sealed record PrintExecutionResult(
    bool SpoolerSubmitted,
    bool CanceledByUser,
    bool IsReprint,
    int PageCount,
    string Message);

/// <summary>
/// Prints millimeter-accurate voucher FixedDocuments using native WPF PrintDialog (including Microsoft Print to PDF).
/// Enforces RBAC permissions, reprint authorization, router-confirmed operational card checks, printable-area
/// verification, audit callback logging, and never conflates spooler submission with physical paper output.
/// </summary>
public sealed class VoucherPrintService
{
    public PrintExecutionResult PrintInteractive(
        UserRole operatorRole,
        IReadOnlyList<PrintableVoucherCard> cards,
        PrintSheetSpec spec,
        bool allowReprint = false,
        string jobDescription = "حضرموت مايكروتيك — طباعة الكروت",
        Action<Guid, bool, bool, string>? recordAudit = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDescription);

        RoleAccessPolicy.RequirePermission(operatorRole, AppPermission.PrintVouchers, nameof(PrintInteractive));
        // The current field-gated application has no trusted live activation/usage reader
        // connected to this printer. Caller-supplied confirmation flags are not authority.
        if (cards.Any(c => !c.IsPreviewSample))
            throw new InvalidOperationException("Operational printing is blocked until trusted voucher verification and print qualification are integrated.");

        bool containsReprint = cards.Any(c => !c.IsPreviewSample &&
            c.PrintState is VoucherPrintState.Printed or VoucherPrintState.Reprinted);

        if (containsReprint && !allowReprint)
        {
            throw new UnauthorizedAccessException("Reprinting previously printed vouchers requires explicit authorization.");
        }

        FixedDocument document = VoucherPrintDocumentBuilder.BuildDocument(cards, spec, allowReprint);
        var dialog = new PrintDialog();
        bool? accepted = dialog.ShowDialog();
        if (accepted != true)
        {
            return new PrintExecutionResult(
                SpoolerSubmitted: false,
                CanceledByUser: true,
                IsReprint: containsReprint,
                PageCount: document.Pages.Count,
                Message: "تم إلغاء الطباعة بواسطة المستخدم.");
        }

        if (dialog.PrintableAreaWidth > 0 && dialog.PrintableAreaHeight > 0)
        {
            double docW = document.DocumentPaginator.PageSize.Width;
            double docH = document.DocumentPaginator.PageSize.Height;
            if (docW > dialog.PrintableAreaWidth + 4.0 || docH > dialog.PrintableAreaHeight + 4.0)
            {
                return new PrintExecutionResult(
                    SpoolerSubmitted: false,
                    CanceledByUser: false,
                    IsReprint: containsReprint,
                    PageCount: document.Pages.Count,
                    Message: "أبعاد الورقة المختارة تتجاوز المساحة القابلة للطباعة في الطابعة المحددة؛ عدّل المقاس أو الهوامش.");
            }
        }

        dialog.PrintDocument(document.DocumentPaginator, jobDescription);

        if (recordAudit is not null)
        {
            foreach (PrintableVoucherCard card in cards)
            {
                if (!card.IsPreviewSample && card.VoucherId.HasValue)
                {
                    bool cardIsReprint = card.PrintState is VoucherPrintState.Printed or VoucherPrintState.Reprinted;
                    recordAudit(card.VoucherId.Value, cardIsReprint, true, jobDescription);
                }
            }
        }

        return new PrintExecutionResult(
            SpoolerSubmitted: true,
            CanceledByUser: false,
            IsReprint: containsReprint,
            PageCount: document.Pages.Count,
            Message: $"تم إرسال {document.Pages.Count} صفحة إلى طابور الطابعة (الإرسال للطابعة لا يثبت خروج الورق فعلياً).");
    }
}
