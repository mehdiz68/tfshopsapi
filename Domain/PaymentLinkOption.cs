using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain
{
    public class PaymentLinkOption
    {
        public const int PaymentType = 10;
        public const int CheckoutBankAccountId = 3;

        [Key, ForeignKey(nameof(BankAccount))]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int BankAccountId { get; set; }
        public BankAccount BankAccount { get; set; }

        [Required, StringLength(200)]
        public string DisplayName { get; set; }

        [StringLength(1000)]
        public string CheckoutDescription { get; set; }

        [Required]
        public string Instructions { get; set; }

        [Required, StringLength(2048)]
        public string DestinationUrl { get; set; }

        public bool IsEnabled { get; set; }
        public Guid? IconAttachmentId { get; set; }
        public attachment Icon { get; set; }

        public int ExpiryHours { get; set; }
        public int CommissionPercent { get; set; }
        public long MinimumPurchaseToman { get; set; }
        public long MaximumPurchaseToman { get; set; }

        public bool AllowsPurchase(long amount)
        {
            return (MinimumPurchaseToman == 0 || amount >= MinimumPurchaseToman)
                && (MaximumPurchaseToman == 0 || amount <= MaximumPurchaseToman);
        }

        public static bool IsValidDestination(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri)
                && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host)
                && string.IsNullOrEmpty(uri.UserInfo);
        }
    }

    public class OrderPaymentLinkVisit
    {
        public long Id { get; set; }

        [Index]
        public Guid OrderId { get; set; }
        public Order Order { get; set; }

        public DateTime VisitedAtUtc { get; set; }
        public decimal AmountToman { get; set; }

        [StringLength(45)]
        public string IpAddress { get; set; }

        [StringLength(512)]
        public string UserAgent { get; set; }

        [StringLength(64)]
        public string SessionFingerprint { get; set; }
    }

    public class OrderPaymentLinkAdminNotice
    {
        [Key, ForeignKey(nameof(Order))]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public Guid OrderId { get; set; }
        public Order Order { get; set; }
        public DateTime ClaimedAtUtc { get; set; }
    }
}
