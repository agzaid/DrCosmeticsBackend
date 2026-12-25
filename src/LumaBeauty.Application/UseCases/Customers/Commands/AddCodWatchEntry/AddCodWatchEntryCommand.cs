using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Customers;

namespace LumaBeauty.Application.UseCases.Customers.Commands.AddCodWatchEntry;

public sealed record AddCodWatchEntryCommand(CodWatchEntryWrite Request, string ActorId)
    : IRequest<Result<CodWatchEntryDto>>;

/// <summary>
/// Puts a phone number, a customer account, or both on the COD watchlist. Flagging an order takes the identifiers
/// from that order. A later flag of the same phone or account updates the existing entry instead of duplicating it.
/// </summary>
public sealed class AddCodWatchEntryCommandHandler
    : IRequestHandler<AddCodWatchEntryCommand, Result<CodWatchEntryDto>>
{
    private const int MaxNoteLength = 500;
    private const int MaxPhoneLength = 64;

    private readonly ICodWatchlistRepository _watchlist;
    private readonly ICodWatchlistQueries _reads;
    private readonly IAdminOrderReadQueries _orders;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public AddCodWatchEntryCommandHandler(
        ICodWatchlistRepository watchlist,
        ICodWatchlistQueries reads,
        IAdminOrderReadQueries orders,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _watchlist = watchlist;
        _reads = reads;
        _orders = orders;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CodWatchEntryDto>> Handle(
        AddCodWatchEntryCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var note = request.Note?.Trim();
        if (note is { Length: > MaxNoteLength })
        {
            errors["note"] = new[] { $"Keep the note to {MaxNoteLength} characters or fewer." };
        }

        if (!Enum.TryParse<CodWatchReason>(request.Reason?.Trim(), true, out var reason)
            || !Enum.IsDefined(reason))
        {
            errors["reason"] = new[] { "Choose why the account or number is being watched." };
        }

        string? customerId = null;
        string? customerEmail = null;
        string? customerName = null;
        string? phone = null;
        string? normalizedPhone = null;
        string? sourceOrderId = null;
        string? sourceOrderNumber = null;

        if (!string.IsNullOrWhiteSpace(request.SourceOrderId))
        {
            var order = await _orders.GetByIdAsync(request.SourceOrderId.Trim(), cancellationToken);
            if (order is null)
            {
                return Result<CodWatchEntryDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Order not found."));
            }

            sourceOrderId = order.Id;
            sourceOrderNumber = order.OrderNumber;
            phone = TrimTo(order.ShippingAddress.MobileNumber, 32);
            if (CodWatchPhone.TryNormalize(phone, out var orderPhone))
            {
                normalizedPhone = orderPhone;
            }

            customerId = string.IsNullOrWhiteSpace(order.CustomerId) ? null : order.CustomerId;
            customerEmail = string.IsNullOrWhiteSpace(order.CustomerEmail)
                ? null
                : order.CustomerEmail.Trim().ToLowerInvariant();
            customerName = TrimTo(order.ShippingAddress.FullName, 200);

            if (normalizedPhone is null && customerId is null)
            {
                errors["phone"] = new[] { "This order has neither a usable account nor an Egyptian mobile number." };
            }
        }
        else
        {
            var phoneInput = request.Phone?.Trim();
            if (!string.IsNullOrWhiteSpace(phoneInput))
            {
                if (phoneInput.Length > MaxPhoneLength || !CodWatchPhone.TryNormalize(phoneInput, out var normalized))
                {
                    errors["phone"] = new[] { "Enter a valid Egyptian mobile number, for example 01012345678." };
                }
                else
                {
                    normalizedPhone = normalized;
                    phone = phoneInput.Length <= 32 ? phoneInput : normalized;
                }
            }

            var emailInput = request.Email?.Trim();
            if (!string.IsNullOrWhiteSpace(emailInput))
            {
                if (emailInput.Length > 254 || !emailInput.Contains('@'))
                {
                    errors["email"] = new[] { "Enter the email address of a customer account." };
                }
                else
                {
                    var customer = await _reads.FindCustomerByEmailAsync(emailInput, cancellationToken);
                    if (customer is null)
                    {
                        errors["email"] = new[] { "No customer account uses this email." };
                    }
                    else
                    {
                        customerId = customer.Id;
                        customerEmail = customer.Email.ToLowerInvariant();
                        customerName = TrimTo(customer.FullName, 200);
                        if (normalizedPhone is null && CodWatchPhone.TryNormalize(customer.MobileNumber, out var customerPhone))
                        {
                            normalizedPhone = customerPhone;
                            phone ??= TrimTo(customer.MobileNumber, 32);
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(phoneInput) && string.IsNullOrWhiteSpace(emailInput))
            {
                errors["identifier"] = new[] { "Enter a phone number or the email of a customer account." };
            }
        }

        if (errors.Count > 0)
        {
            return Result<CodWatchEntryDto>.Fail(
                AppError.Validation(errors, "Please correct the highlighted fields."));
        }

        var actorId = string.IsNullOrWhiteSpace(command.ActorId) ? "admin" : command.ActorId.Trim();
        var now = _clock.UtcNow;
        var matches = await _watchlist.FindMatchesAsync(customerId, normalizedPhone, cancellationToken);

        var entry = matches.FirstOrDefault(candidate =>
                customerId is not null && normalizedPhone is not null
                && candidate.CustomerId == customerId && candidate.NormalizedPhone == normalizedPhone)
            ?? matches.FirstOrDefault(candidate => customerId is not null && candidate.CustomerId == customerId)
            ?? matches.FirstOrDefault(candidate => normalizedPhone is not null && candidate.NormalizedPhone == normalizedPhone);

        if (entry is null)
        {
            entry = new CodWatchEntry
            {
                Id = $"cw-{Guid.NewGuid():N}",
                CreatedAtUtc = now,
                CreatedBy = actorId
            };
            await _watchlist.AddEntryAsync(entry, cancellationToken);
        }

        // Keep identifiers an earlier flag already recorded; fill the missing side when the new evidence supplies it.
        if (entry.CustomerId is null && customerId is not null)
        {
            entry.CustomerId = customerId;
            entry.CustomerEmail = customerEmail;
            entry.CustomerName = customerName;
        }

        if (entry.NormalizedPhone is null && normalizedPhone is not null)
        {
            entry.NormalizedPhone = normalizedPhone;
            entry.Phone = phone;
        }
        else if (entry.Phone is null && phone is not null)
        {
            entry.Phone = phone;
        }

        if (sourceOrderId is not null)
        {
            entry.SourceOrderId = sourceOrderId;
            entry.SourceOrderNumber = sourceOrderNumber;
        }

        entry.Reason = reason;
        entry.Note = string.IsNullOrWhiteSpace(note) ? null : note;
        entry.UpdatedAtUtc = now;
        entry.UpdatedBy = actorId;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<CodWatchEntryDto>.Ok(CodWatchlistMapping.ToDto(entry));
    }

    private static string? TrimTo(string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}
