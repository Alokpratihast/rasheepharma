using Microsoft.EntityFrameworkCore;
using RashePharma.Application.DTOs.CustomerEnquiries;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Infrastructure.Data;

namespace RashePharma.Infrastructure.Repositories;

public sealed class CustomerEnquiryReadRepository : ICustomerEnquiryReadRepository
{
    private readonly ApplicationDbContext _context;

    public CustomerEnquiryReadRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<CustomerEnquiryPageDto> GetPageAsync(
        int userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var enquiries = _context.Enquiries
            .AsNoTracking()
            .Where(enquiry => enquiry.UserId == userId);

        var totalCount = await enquiries.CountAsync(cancellationToken);

        var items = await enquiries
            .OrderByDescending(enquiry => enquiry.CreatedAt)
            .ThenByDescending(enquiry => enquiry.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(enquiry => new CustomerEnquiryListItemDto
            {
                Id = enquiry.Id,
                EnquiryNumber = enquiry.EnquiryNumber,
                EnquiryStatus = enquiry.Status,
                CreatedAt = enquiry.CreatedAt,
                Quotation = _context.Quotations
                    .Where(quotation => quotation.EnquiryId == enquiry.Id)
                    .OrderByDescending(quotation => quotation.CreatedAt)
                    .Select(quotation => new CustomerQuotationSummaryDto
                    {
                        Id = quotation.Id,
                        QuoteNumber = quotation.QuoteNumber,
                        TotalAmount = quotation.TotalAmount,
                        Currency = quotation.Currency,
                        Status = quotation.Status,
                        ValidUntil = quotation.ValidUntil
                    })
                    .FirstOrDefault(),
                Order = _context.Orders
                    .Where(order => order.EnquiryId == enquiry.Id &&
                                    order.UserId == userId)
                    .OrderByDescending(order => order.CreatedAt)
                    .Select(order => new CustomerOrderSummaryDto
                    {
                        Id = order.Id,
                        OrderNumber = order.OrderNumber,
                        TotalAmount = order.TotalAmount,
                        Currency = order.Currency,
                        OrderStatus = order.Status,
                        PaymentStatus = _context.Payments
                            .Where(payment => payment.OrderId == order.Id &&
                                              payment.Status == "Completed")
                            .Any()
                                ? "Completed"
                                : _context.Payments
                                    .Where(payment => payment.OrderId == order.Id)
                                    .OrderByDescending(payment => payment.CreatedAt)
                                    .Select(payment => payment.Status)
                                    .FirstOrDefault() ?? "Unpaid"
                    })
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return new CustomerEnquiryPageDto
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }
}