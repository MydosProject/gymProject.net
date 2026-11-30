using NO23.Web.Domain.Enums;

namespace NO23.Web.Domain.Entities;

// Money the club paid out (rent, salaries, supplies...). Entered by the admin so the payment
// tracking page can show profit and loss next to collections.
public class Expense
{
    public int Id { get; set; }

    // Club day (Istanbul) the expense was paid.
    public DateOnly Date { get; set; }

    public ExpenseCategory Category { get; set; } = ExpenseCategory.Other;

    public decimal Amount { get; set; }

    public string? Description { get; set; }

    public string? CreatedByUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
