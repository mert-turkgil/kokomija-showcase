using Kokomija.Data.Abstract;

namespace Kokomija.Services
{
    public interface IWithdrawalService
    {
        /// <summary>Records a withdrawal as a ticket and sends the buyer the acknowledgement, whether or not the order is found.</summary>
        Task SubmitAsync(WithdrawalForm form, string language);
    }

    /// <summary>
    /// A withdrawal from the public form. It always reaches staff: a buyer's typing mistake doesn't take away their right, so
    /// an order that can't be found still opens a ticket, marked so staff can check it.
    /// </summary>
    public class WithdrawalService : IWithdrawalService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ISupportService _support;
        private readonly ISupportNotifier _notify;
        private readonly IReturnRequestService _returns;
        private readonly ICompanyProfileService _company;

        public WithdrawalService(IUnitOfWork unitOfWork, ISupportService support, ISupportNotifier notify, IReturnRequestService returns, ICompanyProfileService company)
        {
            _unitOfWork = unitOfWork;
            _support = support;
            _notify = notify;
            _returns = returns;
            _company = company;
        }

        public async Task SubmitAsync(WithdrawalForm form, string language)
        {
            var clean = new WithdrawalForm(ReviewText.ToPlain(form.Name), ReviewText.ToPlain(form.OrderNumber), form.Email.Trim(), ReviewText.ToPlain(form.Items));
            var order = await _unitOfWork.Orders.FirstOrDefaultAsync(o => o.OrderNumber == clean.OrderNumber && o.CustomerEmail == clean.Email);
            var window = order == null ? (ReturnChance?)null : await _returns.WindowAsync(order);

            var text = WithdrawalNote.For(clean, order != null, window);
            var ticket = await _support.CreateAsync(new NewSupportTicket(null, clean.Name, clean.Email, clean.Name,
                $"Odstąpienie od umowy: {clean.OrderNumber}", SupportCategories.Withdrawal, order?.Id, text));

            await _notify.ToShopAsync(ticket, text);
            await _notify.WithdrawalReceivedAsync(ticket, clean.OrderNumber, (await _company.GetAsync()).ReturnsTo, language);
        }
    }
}
