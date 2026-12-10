using Bewegdeal.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bewegdeal.Data
{
    public class SqlContext(DbContextOptions<SqlContext> options, IConfiguration configuration) : DbContext(options)
    {
        private readonly string _prefix = configuration["Database:TablePrefix"] ?? "";

        #region DbSets
        public DbSet<UserEntity> Users => Set<UserEntity>();
        public DbSet<UserRatingEntity> UserRatings => Set<UserRatingEntity>();
        public DbSet<UserContactEntity> UserContacts => Set<UserContactEntity>();
        public DbSet<SettingsEntity> Settings => Set<SettingsEntity>();
        public DbSet<RequestEntity> Requests => Set<RequestEntity>();
        public DbSet<RequestFileEntity> RequestFiles => Set<RequestFileEntity>();
        public DbSet<RequestProposalEntity> RequestProposals => Set<RequestProposalEntity>();
        public DbSet<FraudWordEntity> FraudWords => Set<FraudWordEntity>();
        public DbSet<InvoiceEntity> Invoices => Set<InvoiceEntity>();
        public DbSet<ChatEntity> Chats => Set<ChatEntity>();
        public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();

        #endregion

        public async Task EnsureTablesAsync()
        {
            var database = Database.GetService<IRelationalDatabaseCreator>();

            // Create the database itself if it does not exist yet
            if (!await database.ExistsAsync())
            {
                await database.CreateAsync();
            }

            var connection = Database.GetDbConnection();
            await connection.OpenAsync();

            // Generate the full DDL script from the current EF Core model and
            // patch every CREATE statement to be idempotent before executing
            var statements = Database.GenerateCreateScript()
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(i => i.Trim())
                .Where(i => i.Length > 0);

            var isMySql = Database.ProviderName?.Contains("MySql") ?? false;

            foreach (var statement in statements)
            {
                var isIndex = statement.StartsWith("CREATE INDEX") ||
                              statement.StartsWith("CREATE UNIQUE INDEX");

                // UNIQUE must be replaced before INDEX to avoid partial match.
                // MySQL does not support IF NOT EXISTS for indexes â€” handled via try-catch below instead.
                var sql = statement.Replace("CREATE TABLE ", "CREATE TABLE IF NOT EXISTS ");

                if (!isMySql)
                {
                    sql = sql.Replace("CREATE INDEX ", "CREATE INDEX IF NOT EXISTS ")
                             .Replace("CREATE UNIQUE INDEX ", "CREATE UNIQUE INDEX IF NOT EXISTS ");
                }

                using var command = connection.CreateCommand();
                command.CommandText = sql;

                try
                {
                    await command.ExecuteNonQueryAsync();
                }
                catch when (isMySql && isIndex)
                {
                    // MySQL does not support IF NOT EXISTS for indexes;
                    // ignore "index already exists" errors
                }
            }

            await connection.CloseAsync();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureUsers(modelBuilder);
            ConfigureUserRatings(modelBuilder);
            ConfigureUserContacts(modelBuilder);
            ConfigureSettings(modelBuilder);
            ConfigureRequests(modelBuilder);
            ConfigureRequestFiles(modelBuilder);
            ConfigureRequestProposals(modelBuilder);
            ConfigureFraudWords(modelBuilder);
            ConfigureInvoices(modelBuilder);
            ConfigureChats(modelBuilder);
            ConfigureChatMessages(modelBuilder);
        }

        private void ConfigureUsers(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserEntity>(e =>
            {
                e.ToTable(_prefix + "Users");

                e.HasKey(u => u.Id);
                e.Property(u => u.Id).ValueGeneratedOnAdd();

                e.HasIndex(u => u.Id).IsUnique();
                e.HasIndex(u => u.Email).IsUnique();
                e.HasIndex(u => u.Role);
                e.HasIndex(u => u.Status);
                e.HasIndex(u => u.Number);

                e.Property(r => r.Rating).IsRequired().HasPrecision(18, 1);
                e.Property(u => u.Password).IsRequired().HasMaxLength(64);
                e.Property(u => u.Salt).IsRequired();
                e.Property(u => u.Role).IsRequired().HasMaxLength(16);
                e.Property(u => u.Name).IsRequired().HasMaxLength(128);
                e.Property(u => u.Email).IsRequired().HasMaxLength(32);
                e.Property(u => u.Mobile).IsRequired().HasMaxLength(16);
                e.Property(u => u.Status).IsRequired().HasMaxLength(16);
                e.Property(u => u.Number).HasMaxLength(16);
                e.Property(u => u.ContactId).IsRequired().HasDefaultValue(0L);
                e.Property(u => u.Avatar).HasMaxLength(256).IsRequired(false);
                e.Property(u => u.Theme).IsRequired().HasMaxLength(8).HasDefaultValue("light");
                e.Property(u => u.AcquaintedHIW).IsRequired().HasDefaultValue(false);
                e.Property(u => u.CreateDate).IsRequired();
                e.Property(u => u.TermsAndConditionsAcceptDate).IsRequired();
                e.Property(u => u.Interests)
                    .HasMaxLength(128)
                    .HasConversion(
                        i => string.Join(',', i),
                        i => i.Split(',', StringSplitOptions.RemoveEmptyEntries),
                        new ValueComparer<string[]>(
                            (a, b) => a!.SequenceEqual(b!),
                            i => i.Aggregate(0, (hash, s) => HashCode.Combine(hash, s.GetHashCode())),
                            i => i.ToArray()
                        )
                    );
            });
        }

        private void ConfigureUserRatings(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserRatingEntity>(e =>
            {
                e.ToTable(_prefix + "UserRatings");

                e.HasKey(f => f.Id);
                e.Property(f => f.Id).ValueGeneratedOnAdd();

                e.HasIndex(f => f.UserId);

                e.Property(f => f.UserId).IsRequired();
                e.Property(f => f.EvaluatorId).IsRequired();
                e.Property(i => i.CreateDate).IsRequired();
                e.Property(r => r.Value).IsRequired().HasPrecision(18, 1);
            });
        }

        private void ConfigureUserContacts(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserContactEntity>(e =>
            {
                e.ToTable(_prefix + "UserContacts");

                e.HasKey(c => c.Id);
                e.Property(c => c.Id).ValueGeneratedOnAdd();

                e.HasIndex(c => c.UserId);

                e.Property(c => c.UserId).IsRequired();
                e.Property(c => c.Address).HasMaxLength(256).IsRequired(false);
                e.Property(c => c.Owner).HasMaxLength(128).IsRequired(false);
                e.Property(c => c.City).HasMaxLength(64).IsRequired(false);
                e.Property(c => c.ZipCode).HasMaxLength(8).IsRequired(false);
                e.Property(c => c.ServiceTerms).HasMaxLength(256).IsRequired(false);
                e.Property(c => c.CreateDate).IsRequired();
            });
        }

        private void ConfigureRequests(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RequestEntity>(e =>
            {
                e.ToTable(_prefix + "Requests");

                e.HasKey(r => r.Id);
                e.Property(r => r.Id).ValueGeneratedOnAdd();

                e.HasIndex(r => r.Number).IsUnique();
                e.HasIndex(r => r.Status);
                e.HasIndex(r => r.Service);
                e.HasIndex(r => r.CompanyId);
                e.HasIndex(r => r.CustomerId);
                e.HasIndex(r => new { r.CustomerId, r.Status });
                e.HasIndex(r => r.AgreementId);

                e.Property(r => r.Number).IsRequired().HasMaxLength(36);
                e.Property(r => r.CreateDate).IsRequired();
                e.Property(r => r.Status).IsRequired().HasMaxLength(16);
                e.Property(r => r.Service).IsRequired().HasMaxLength(16);
                e.Property(r => r.Title).IsRequired().HasMaxLength(64);
                e.Property(r => r.Description).IsRequired().HasMaxLength(2048);
                e.Property(r => r.PickupAddress).IsRequired().HasMaxLength(512);
                e.Property(r => r.PickupZipCode).IsRequired(false).HasMaxLength(8);
                e.Property(r => r.DeliveryAddress).IsRequired().HasMaxLength(512);
                e.Property(r => r.DeliveryZipCode).IsRequired(false).HasMaxLength(8);
                e.Property(r => r.CustomerId).IsRequired();
                e.Property(r => r.CompanyId).IsRequired(false);
                e.Property(r => r.Companies).IsRequired(false).HasMaxLength(2048);
                e.Property(r => r.Cost).IsRequired().HasPrecision(18, 2);
                e.Property(r => r.Currency).IsRequired().HasMaxLength(4);
                e.Property(r => r.ASAP).IsRequired();
                e.Property(r => r.Date).IsRequired(false)
                    .HasConversion(
                        v => v.HasValue ? v.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                        v => v.HasValue ? DateOnly.FromDateTime(v.Value) : null
                    );
                e.Property(r => r.Time).IsRequired(false)
                    .HasConversion(
                        v => v.HasValue ? v.Value.ToTimeSpan() : (TimeSpan?)null,
                        v => v.HasValue ? TimeOnly.FromTimeSpan(v.Value) : null
                    );
                e.Property(r => r.AgreementId).IsRequired(false);
                e.Property(r => r.VehicleType).IsRequired(false).HasMaxLength(128);
                e.Property(r => r.VehicleCondition).IsRequired(false).HasMaxLength(16);
                e.Property(r => r.PresentElevator).IsRequired().HasDefaultValue(false);
                e.Property(r => r.PresentParking).IsRequired().HasDefaultValue(false);
            });
        }

        private void ConfigureRequestProposals(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RequestProposalEntity>(e =>
            {
                e.ToTable(_prefix + "RequestProposals");

                e.HasKey(p => p.Id);
                e.Property(p => p.Id).ValueGeneratedOnAdd();

                e.HasIndex(p => p.Status);
                e.HasIndex(p => p.Service);
                e.HasIndex(p => p.ChatId);
                e.HasIndex(p => p.RequestId);
                e.HasIndex(p => p.CompanyId);
                e.HasIndex(p => p.CustomerId);
                e.HasIndex(p => p.InvoiceId);

                e.Property(p => p.ChatId).IsRequired(false);
                e.Property(p => p.RequestId).IsRequired();
                e.Property(p => p.CompanyId).IsRequired();
                e.Property(p => p.CompanyContactId).IsRequired();
                e.Property(p => p.CustomerId).IsRequired();
                e.Property(p => p.InvoiceId).IsRequired();
                e.Property(p => p.CreateDate).IsRequired();
                e.Property(p => p.Cost).IsRequired().HasPrecision(18, 2);
                e.Property(p => p.Currency).IsRequired().HasMaxLength(4);
                e.Property(p => p.Status).IsRequired().HasMaxLength(16);
                e.Property(p => p.Service).IsRequired().HasMaxLength(16);
                e.Property(p => p.ReactionDate).IsRequired(false);
                e.Property(p => p.ReactionUserId).IsRequired(false);
                e.Property(p => p.ReactionReason).IsRequired(false).HasMaxLength(1024);
                e.Property(p => p.Date).IsRequired(true)
                    .HasConversion(
                        v => v.HasValue ? v.Value.ToDateTime(TimeOnly.MinValue) : (DateTime?)null,
                        v => v.HasValue ? DateOnly.FromDateTime(v.Value) : null
                    );
                e.Property(p => p.Time).IsRequired(true)
                    .HasConversion(
                        v => v.HasValue ? v.Value.ToTimeSpan() : (TimeSpan?)null,
                        v => v.HasValue ? TimeOnly.FromTimeSpan(v.Value) : null
                    );
            });
        }

        private void ConfigureRequestFiles(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RequestFileEntity>(e =>
            {
                e.ToTable(_prefix + "RequestFiles");

                e.HasKey(f => f.Id);
                e.Property(f => f.Id).ValueGeneratedOnAdd();

                e.HasIndex(f => f.RequestId);
                e.HasIndex(f => f.IsMain);

                e.Property(f => f.Size).IsRequired();
                e.Property(f => f.IsMain).IsRequired();
                e.Property(f => f.RequestId).IsRequired();
                e.Property(f => f.Type).IsRequired().HasMaxLength(8);
                e.Property(f => f.File).IsRequired().HasMaxLength(256);
            });
        }

        private void ConfigureFraudWords(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<FraudWordEntity>(e =>
            {
                e.ToTable(_prefix + "FraudWords");

                e.HasKey(w => w.Id);
                e.Property(w => w.Id).ValueGeneratedOnAdd();
                e.Property(w => w.Word).IsRequired().HasMaxLength(128);
            });
        }

        private void ConfigureInvoices(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<InvoiceEntity>(e =>
            {
                e.ToTable(_prefix + "Invoices");

                e.HasKey(i => i.Id);
                e.Property(i => i.Id).ValueGeneratedOnAdd();

                e.HasIndex(i => i.Number).IsUnique();
                e.HasIndex(i => i.RequestNumber);
                e.HasIndex(i => i.Status);
                e.HasIndex(i => i.Service);
                e.HasIndex(i => i.RequestId);
                e.HasIndex(i => i.ProposalId);
                e.HasIndex(i => i.CustomerId);
                e.HasIndex(i => i.CompanyId);
                e.HasIndex(i => i.NotificationSent);

                e.Property(i => i.Number).IsRequired().HasMaxLength(36);
                e.Property(i => i.RequestNumber).IsRequired().HasMaxLength(36);
                e.Property(i => i.Status).IsRequired().HasMaxLength(16);
                e.Property(i => i.Service).IsRequired().HasMaxLength(16);
                e.Property(i => i.RequestId).IsRequired();
                e.Property(i => i.ProposalId).IsRequired();
                e.Property(i => i.CustomerId).IsRequired();
                e.Property(i => i.CompanyId).IsRequired();
                e.Property(i => i.CompanyContactId).IsRequired();

                e.Property(i => i.Currency).IsRequired().HasMaxLength(4);
                e.Property(i => i.TaxPersent).IsRequired();
                e.Property(i => i.CommissionPersent).IsRequired();
                e.Property(i => i.ServiceCost).IsRequired().HasPrecision(18, 2);
                e.Property(i => i.TaxCost).IsRequired().HasPrecision(18, 2);
                e.Property(i => i.CommissionCost).IsRequired().HasPrecision(18, 2);
                e.Property(i => i.TotalCost).IsRequired().HasPrecision(18, 2);
                e.Property(i => i.NotificationSent).IsRequired();
                e.Property(i => i.CreateDate).IsRequired();
                e.Property(i => i.DueDate).IsRequired();
                e.Property(i => i.PaymentDate).IsRequired(false);
            });
        }

        private void ConfigureChats(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ChatEntity>(e =>
            {
                e.ToTable(_prefix + "Chats");

                e.HasKey(c => c.Id);
                e.Property(c => c.Id).ValueGeneratedOnAdd();

                e.HasIndex(c => c.Key).IsUnique();
                e.HasIndex(c => c.RequestId);
                e.HasIndex(c => c.RequestNumber);
                e.HasIndex(c => c.Fraud);
                e.HasIndex(c => c.Status);
                e.HasIndex(c => c.CustomerId);
                e.HasIndex(c => new { c.CompanyId, c.Status });

                e.Property(c => c.Key).IsRequired().HasMaxLength(32);
                e.Property(r => r.RequestNumber).IsRequired().HasMaxLength(36);
                e.Property(c => c.RequestId).IsRequired();
                e.Property(c => c.CustomerId).IsRequired();
                e.Property(c => c.CompanyId).IsRequired();
                e.Property(c => c.Fraud).IsRequired().HasMaxLength(16);
                e.Property(c => c.Status).IsRequired().HasMaxLength(16);
                e.Property(c => c.CreateDate).IsRequired();
            });
        }

        private void ConfigureChatMessages(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ChatMessageEntity>(e =>
            {
                e.ToTable(_prefix + "ChatMessages");

                e.HasKey(m => m.Id);
                e.Property(m => m.Id).ValueGeneratedOnAdd();

                e.HasIndex(m => m.ChatId);
                e.HasIndex(m => new { m.ChatId, m.IsRead });
                e.HasIndex(m => m.SenderId);

                e.Property(m => m.ChatId).IsRequired();
                e.Property(m => m.SenderId).IsRequired();
                e.Property(m => m.Content).IsRequired().HasMaxLength(1024);
                e.Property(m => m.SentDate).IsRequired();
                e.Property(m => m.IsRead).IsRequired().HasDefaultValue(false);
                e.Property(m => m.IsFraud).IsRequired().HasDefaultValue(false);
                e.Property(m => m.IsAutoGenerated).IsRequired().HasDefaultValue(false);
            });
        }

        private void ConfigureSettings(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SettingsEntity>(e =>
            {
                e.ToTable(_prefix + "Settings");

                e.HasKey(s => s.Id);
                e.Property(s => s.Id).ValueGeneratedNever();

                e.Property(s => s.AboutUs).IsRequired();
                e.Property(s => s.PrivacyPolicy).IsRequired();
                e.Property(s => s.TermsAndConditionsContentCustomer).IsRequired();
                e.Property(s => s.TermsAndConditionsContentCompany).IsRequired();
                e.Property(s => s.TermsAndConditionsContentDateCustomer).IsRequired();
                e.Property(s => s.TermsAndConditionsContentDateCompany).IsRequired();
                e.Property(s => s.RequestNegotiationMinutes).IsRequired();
                e.Property(s => s.RequestImageMaxCount).IsRequired();
                e.Property(s => s.RequestImageMaxSize).IsRequired();
                e.Property(s => s.RequestVideoMaxCount).IsRequired();
                e.Property(s => s.RequestVideoMaxSize).IsRequired();
                e.Property(s => s.RequestMediaIsRequired).IsRequired();
                e.Property(s => s.InvoiceCommissionPersent).IsRequired();
                e.Property(s => s.InvoiceTaxPersent).IsRequired();
                e.Property(s => s.InvoiceDueDays).IsRequired();
                e.Property(s => s.MobilePrefix).IsRequired();
            });
        }
    }
}
