using RashePharma.Application.DTOs.Admin;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
namespace RashePharma.Application.Services;
public sealed class CustomerDetailsService : ICustomerDetailsService
{
 private readonly ICustomerDetailsRepository _repository;
 public CustomerDetailsService(ICustomerDetailsRepository repository)=>_repository=repository;
 public async Task<CustomerListResponseDto> SearchAsync(string? search,int page,int pageSize,CancellationToken cancellationToken=default)
 {page=Math.Max(1,page);pageSize=Math.Clamp(pageSize,1,100);var(users,total)=await _repository.SearchRegisteredCustomersAsync(search,page,pageSize,cancellationToken);return new(){Page=page,PageSize=pageSize,TotalCount=total,Items=users.Select(ToListItem).ToList()};}
 private static CustomerListItemDto ToListItem(RashePharma.Domain.Entities.User u)=>new(){Id=u.Id,Name=(u.FirstName+" "+u.LastName).Trim(),Email=u.Email,PhoneNumber=u.PhoneNumber,Role=u.Role.Name,IsActive=u.IsActive,RegisteredAt=u.CreatedAt};
 public async Task<CustomerDetailsDto?> GetDetailsAsync(int userId,CancellationToken cancellationToken=default)
 {
  var u=await _repository.GetRegisteredCustomerAsync(userId,cancellationToken);if(u==null)return null;
  var orders=await _repository.GetCustomerOrdersAsync(userId,cancellationToken);var enquiries=await _repository.GetCustomerEnquiriesAsync(userId,cancellationToken);var quotes=await _repository.GetCustomerQuotationsAsync(userId,cancellationToken);
  return new CustomerDetailsDto{Customer=ToListItem(u),
   Addresses=u.Addresses.OrderByDescending(a=>a.IsDefault).ThenByDescending(a=>a.CreatedAt).Select(a=>new CustomerAddressDto{Id=a.Id,AddressLine1=a.AddressLine1,AddressLine2=a.AddressLine2,City=a.City,State=a.State,PostalCode=a.PostalCode,Country=a.Country,AddressType=a.AddressType,IsDefault=a.IsDefault}).ToList(),
   Orders=orders.Select(o=>new CustomerOrderDto{Id=o.Id,OrderNumber=o.OrderNumber,TotalAmount=o.TotalAmount,Currency=o.Currency,Status=o.Status,CreatedAt=o.CreatedAt,Items=o.Items.Select(i=>new CustomerOrderItemDto{ProductName=i.ProductName,Strength=i.Strength,PackSize=i.PackSize,Quantity=i.Quantity,UnitPrice=i.UnitPrice}).ToList(),Payments=o.Payments.OrderByDescending(p=>p.CreatedAt).Select(p=>new CustomerPaymentDto{Id=p.Id,Amount=p.Amount,Currency=p.Currency,Status=p.Status,PaymentMethod=p.PaymentMethod,ProviderReference=p.PayPalCaptureId??p.PayPalOrderId??p.StripePaymentIntentId??p.StripeSessionId,CreatedAt=p.CreatedAt}).ToList()}).ToList(),
   Enquiries=enquiries.Select(e=>new CustomerEnquiryDto{Id=e.Id,EnquiryNumber=e.EnquiryNumber,Status=e.Status,CreatedAt=e.CreatedAt,Items=e.Items.Select(i=>new CustomerEnquiryItemDto{ProductName=i.ProductVariant.Product.Name,Strength=i.ProductVariant.Strength,PackSize=i.ProductVariant.PackSize,Quantity=i.Quantity}).ToList()}).ToList(),
   Quotations=quotes.Select(q=>new CustomerQuotationDto{Id=q.Id,QuoteNumber=q.QuoteNumber,EnquiryId=q.EnquiryId,TotalAmount=q.TotalAmount,Currency=q.Currency,Status=q.Status,ValidUntil=q.ValidUntil,CreatedAt=q.CreatedAt,Items=q.Items.Select(i=>new CustomerQuotationItemDto{ProductName=i.ProductVariant.Product.Name,Strength=i.ProductVariant.Strength,PackSize=i.ProductVariant.PackSize,Quantity=i.Quantity,UnitPrice=i.UnitPrice,TotalPrice=i.TotalPrice}).ToList()}).ToList()};
 }
}