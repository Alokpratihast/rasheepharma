using Moq;
using RashePharma.Application.Interfaces;
using RashePharma.Application.Interfaces.Repositories;
using RashePharma.Application.Interfaces.Services;
using RashePharma.Application.Services;
using RashePharma.Domain.Entities;
using Xunit;

namespace RashePharma.Api.Tests;

public sealed class PaymentCompletionServiceTests
{
    [Fact]
    public async Task CompleteAsync_WhenPaymentIsCancelled_RejectsCompletionBeforeOpeningTransaction()
    {
        var payment = new Payment { Id = 17, OrderId = 42, Status = "Cancelled", PaymentMethod = "PayPal" };
        var order = new Order { Id = 42, Status = "Approved", OrderNumber = "RP-42" };
        var (service, payments, orders, notifications, unitOfWork, emailService, _) = CreateService(true);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CompleteAsync(payment, order, "PayPal", "CAPTURE-OLD"));

        Assert.Contains("cancelled payment attempt", exception.Message, StringComparison.OrdinalIgnoreCase);
        payments.Verify(x => x.TryMarkCompletedAsync(
            It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
        orders.Verify(x => x.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()), Times.Never);
        notifications.Verify(x => x.AddAsync(It.IsAny<EmailNotification>()), Times.Never);
        unitOfWork.Verify(x => x.BeginTransactionAsync(), Times.Never);
        emailService.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
        Assert.Equal("Approved", order.Status);
    }

    [Fact]
    public async Task CompleteAsync_WhenCompareAndSetWins_CreatesPaidHistoryAndInvoiceOnce()
    {
        var payment = new Payment { Id = 17, OrderId = 42, Status = "Pending", PaymentMethod = "PayPal" };
        var order = new Order { Id = 42, Status = "Approved", OrderNumber = "RP-42" };
        var (service, payments, orders, notifications, unitOfWork, emailService, transaction) = CreateService(true);

        await service.CompleteAsync(payment, order, "PayPal", "CAPTURE-1");

        payments.Verify(x => x.TryMarkCompletedAsync(17, "PayPal", "CAPTURE-1", null, It.IsAny<CancellationToken>()), Times.Once);
        orders.Verify(x => x.UpdateAsync(order), Times.Once);
        orders.Verify(x => x.AddStatusHistoryAsync(It.Is<OrderStatusHistory>(h =>
            h.OrderId == 42 && h.Status == "Paid")), Times.Once);
        notifications.Verify(x => x.AddAsync(It.Is<EmailNotification>(n =>
            n.OrderId == 42 && n.Type == "OrderInvoice" && n.Status == "Pending")), Times.Once);
        unitOfWork.Verify(x => x.SaveChangesAsync(), Times.Once);
        transaction.Verify(x => x.CommitAsync(), Times.Once);
        transaction.Verify(x => x.RollbackAsync(), Times.Never);
        emailService.Verify(x => x.ProcessPendingNotificationsAsync(10), Times.Once);
        Assert.Equal("Paid", order.Status);
    }

    [Fact]
    public async Task CompleteAsync_WhenAnotherRequestAlreadyCompletedPayment_DoesNotDuplicateSideEffects()
    {
        var payment = new Payment { Id = 17, OrderId = 42, Status = "Pending", PaymentMethod = "PayPal" };
        var order = new Order { Id = 42, Status = "Approved", OrderNumber = "RP-42" };
        var (service, payments, orders, notifications, unitOfWork, emailService, transaction) = CreateService(false);

        await service.CompleteAsync(payment, order, "PayPal", "CAPTURE-1");

        payments.Verify(x => x.TryMarkCompletedAsync(17, "PayPal", "CAPTURE-1", null, It.IsAny<CancellationToken>()), Times.Once);
        orders.Verify(x => x.UpdateAsync(It.IsAny<Order>()), Times.Never);
        orders.Verify(x => x.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()), Times.Never);
        notifications.Verify(x => x.AddAsync(It.IsAny<EmailNotification>()), Times.Never);
        unitOfWork.Verify(x => x.SaveChangesAsync(), Times.Never);
        transaction.Verify(x => x.CommitAsync(), Times.Once);
        transaction.Verify(x => x.RollbackAsync(), Times.Never);
        emailService.Verify(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()), Times.Never);
    }


    [Fact]
    public async Task CompleteAsync_WhenTwoCapturesRace_CreatesOrderHistoryAndInvoiceOnlyOnce()
    {
        var payment = new Payment { Id = 17, OrderId = 42, Status = "Pending", PaymentMethod = "PayPal" };
        var order = new Order { Id = 42, Status = "Approved", OrderNumber = "RP-42" };
        var (service, payments, orders, notifications, unitOfWork, emailService, _) = CreateService(false);
        var completionWinner = 0;

        payments.Setup(x => x.TryMarkCompletedAsync(
                17, "PayPal", It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Interlocked.CompareExchange(ref completionWinner, 1, 0) == 0);

        await Task.WhenAll(
            service.CompleteAsync(payment, order, "PayPal", "CAPTURE-A"),
            service.CompleteAsync(payment, order, "PayPal", "CAPTURE-B"));

        Assert.Equal(1, completionWinner);
        orders.Verify(x => x.AddStatusHistoryAsync(It.IsAny<OrderStatusHistory>()), Times.Once);
        notifications.Verify(x => x.AddAsync(It.Is<EmailNotification>(n =>
            n.OrderId == 42 && n.Type == "OrderInvoice")), Times.Once);
        unitOfWork.Verify(x => x.SaveChangesAsync(), Times.Once);
        emailService.Verify(x => x.ProcessPendingNotificationsAsync(10), Times.Once);
    }

    [Fact]
    public async Task CompleteAsync_WhenPaymentDoesNotBelongToOrder_ThrowsBeforeOpeningTransaction()
    {
        var payment = new Payment { Id = 17, OrderId = 99, Status = "Pending" };
        var order = new Order { Id = 42, Status = "Approved" };
        var (service, _, _, _, unitOfWork, _, _) = CreateService(true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CompleteAsync(payment, order, "PayPal", "CAPTURE-1"));

        unitOfWork.Verify(x => x.BeginTransactionAsync(), Times.Never);
    }

    private static (
        PaymentCompletionService Service,
        Mock<IPaymentRepository> Payments,
        Mock<IOrderRepository> Orders,
        Mock<IEmailNotificationRepository> Notifications,
        Mock<IUnitOfWork> UnitOfWork,
        Mock<IEmailNotificationService> EmailService,
        Mock<ITransaction> Transaction) CreateService(bool compareAndSetWins)
    {
        var payments = new Mock<IPaymentRepository>();
        payments.Setup(x => x.TryMarkCompletedAsync(
                It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(compareAndSetWins);

        var orders = new Mock<IOrderRepository>();
        var notifications = new Mock<IEmailNotificationRepository>();
        var transaction = new Mock<ITransaction>();
        transaction.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.BeginTransactionAsync()).ReturnsAsync(transaction.Object);
        unitOfWork.Setup(x => x.SaveChangesAsync()).ReturnsAsync(1);

        var emailService = new Mock<IEmailNotificationService>();
        emailService.Setup(x => x.ProcessPendingNotificationsAsync(It.IsAny<int>()))
            .ReturnsAsync(0);

        var service = new PaymentCompletionService(
            payments.Object,
            orders.Object,
            notifications.Object,
            unitOfWork.Object,
            emailService.Object);

        return (service, payments, orders, notifications, unitOfWork, emailService, transaction);
    }
}
