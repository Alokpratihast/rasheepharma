using Microsoft.EntityFrameworkCore;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Domain.Entities;
using RashePharma.Infrastructure.Data;
namespace RashePharma.Infrastructure.Repositories;
public sealed class CustomerDetailsRepository : ICustomerDetailsRepository
{
 private readonly ApplicationDbContext _context;
 public CustomerDetailsRepository(ApplicationDbContext context)=>_context=context;
 private IQueryable<User> RegisteredCustomers()=>_context.Users.AsNoTracking().Include(u=>u.Role).Where(u=>u.Role.Name!="Admin");
 public async Task<(IReadOnlyList<User> Items,int TotalCount)> SearchRegisteredCustomersAsync(string? search,int page,int pageSize,CancellationToken cancellationToken=default)
 {
  var query=RegisteredCustomers();
  if(!string.IsNullOrWhiteSpace(search)){var term=search.Trim();query=query.Where(u=>u.FirstName.Contains(term)||u.LastName.Contains(term)||(u.FirstName+" "+u.LastName).Contains(term)||u.Email.Contains(term)||(u.PhoneNumber!=null&&u.PhoneNumber.Contains(term))||u.Id.ToString()==term);}
  var total=await query.CountAsync(cancellationToken);
  var items=await query.OrderByDescending(u=>u.CreatedAt).ThenByDescending(u=>u.Id).Skip((page-1)*pageSize).Take(pageSize).ToListAsync(cancellationToken);
  return(items,total);
 }
 public Task<User?> GetRegisteredCustomerAsync(int userId,CancellationToken cancellationToken=default)=>RegisteredCustomers().Include(u=>u.Addresses).FirstOrDefaultAsync(u=>u.Id==userId,cancellationToken);
 public Task<List<Order>> GetCustomerOrdersAsync(int userId,CancellationToken cancellationToken=default)=>_context.Orders.AsNoTracking().Where(o=>o.UserId==userId).Include(o=>o.Items).Include(o=>o.StatusHistory).Include(o=>o.Payments).OrderByDescending(o=>o.CreatedAt).ToListAsync(cancellationToken);
 public Task<List<Enquiry>> GetCustomerEnquiriesAsync(int userId,CancellationToken cancellationToken=default)=>_context.Enquiries.AsNoTracking().Where(e=>e.UserId==userId).Include(e=>e.Items).ThenInclude(i=>i.ProductVariant).ThenInclude(v=>v.Product).OrderByDescending(e=>e.CreatedAt).ToListAsync(cancellationToken);
 public Task<List<Quotation>> GetCustomerQuotationsAsync(int userId,CancellationToken cancellationToken=default)=>_context.Quotations.AsNoTracking().Where(q=>q.UserId==userId||(q.UserId==null&&q.Enquiry.UserId==userId)).Include(q=>q.Items).ThenInclude(i=>i.ProductVariant).ThenInclude(v=>v.Product).OrderByDescending(q=>q.CreatedAt).ToListAsync(cancellationToken);
}