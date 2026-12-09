using Invoiceflow.Api.Auth;
using Invoiceflow.Api.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Invoiceflow.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options, CurrentUser currentUser, FieldCipher cipher) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<LineItem> LineItems => Set<LineItem>();
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    // Read fresh on every query, so each request only sees the rows of the account it's working in:
    // the signed-in user's own, or the one they joined as a team member
    string? CurrentAccountId => currentUser.AccountId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder); // builds the Identity tables, must come first

        // Encrypted at rest (Data/FieldCipher.cs). The converters keep the cipher, not this context.
        var fields = cipher;
        ValueConverter<string, string> Encrypted(string purpose) =>
            new(v => fields.Encrypt(v, purpose), v => fields.Decrypt(v, purpose));

        modelBuilder.Entity<ApplicationUser>(u =>
        {
            u.HasIndex(x => x.NormalizedEmail).IsUnique().HasDatabaseName("EmailIndex");
            u.Property(x => x.FullName).HasMaxLength(100).IsRequired();
            u.Property(x => x.BusinessName).HasMaxLength(200);
        });

        modelBuilder.Entity<Client>(c =>
        {
            c.Property(x => x.Name).HasMaxLength(200).IsRequired();
            // Encrypted at rest: a copy of the database shows only ciphertext. No length limit on the column,
            // because ciphertext is longer than the text. ClientInput still caps what can be typed (254 and 500).
            c.Property(x => x.Email).IsRequired().HasConversion(Encrypted(FieldEncryption.ClientEmail));
            c.Property(x => x.Company).HasMaxLength(200);
            // (ValueConverter): Address can be null, and EF never runs a converter on null, so the plain overload fits
            c.Property(x => x.Address).HasConversion((ValueConverter)Encrypted(FieldEncryption.ClientAddress));

            c.HasOne<ApplicationUser>().WithMany()
                .HasForeignKey(x => x.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);

            // Safety net: even a query that forgets to filter only sees the signed-in user's clients
            c.HasQueryFilter(x => x.OwnerId == CurrentAccountId);
        });

        modelBuilder.Entity<Invoice>(i =>
        {
            // Stored as text ("Draft", "Paid"), so reordering the enum can never change saved invoices
            i.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            i.Property(x => x.Notes).HasMaxLength(2000);
            i.Property(x => x.Subtotal).HasPrecision(18, 2);
            i.Property(x => x.Tax).HasPrecision(18, 2);
            i.Property(x => x.Total).HasPrecision(18, 2);
            i.Property(x => x.TaxRate).HasPrecision(5, 4); // 0.0500 = 5%

            i.HasOne<ApplicationUser>().WithMany()
                .HasForeignKey(x => x.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);

            // A client that has invoices can't be deleted by accident
            i.HasOne(x => x.Client).WithMany()
                .HasForeignKey(x => x.ClientId)
                .OnDelete(DeleteBehavior.Restrict);

            i.HasIndex(x => new { x.OwnerId, x.Status }); // the invoices list filters by status 
            // INV-0001, INV-0002, etc. is a per-user sequence, so the database refuses duplicates
            i.HasIndex(x => new { x.OwnerId, x.Number }).IsUnique();
            i.Property(x => x.StripePaymentIntentId).HasMaxLength(255);
            // The Day 33 webhook finds invoices by this, and one payment can never belong to two invoices
            i.HasIndex(x => x.StripePaymentIntentId).IsUnique(); 
            
            // Same safety net as clients, from day one
            i.HasQueryFilter(x => x.OwnerId == CurrentAccountId);
        });

        modelBuilder.Entity<LineItem>(li =>
        {
            li.Property(x => x.Description).HasMaxLength(500).IsRequired();
            li.Property(x => x.Quantity).HasPrecision(9, 2);
            li.Property(x => x.UnitPrice).HasPrecision(18, 2);

            li.HasOne(x => x.Invoice).WithMany(x => x.LineItems)
                .HasForeignKey(x => x.InvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            // Line items have no owner column, so they follow their invoice's owner
            li.HasQueryFilter(x => x.Invoice.OwnerId == CurrentAccountId);
        });

        modelBuilder.Entity<RecoveryCode>(r =>
        {
            r.Property(x => x.Hash).HasMaxLength(200).IsRequired();
            r.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            r.HasIndex(x => x.UserId);
        });

        // No query filter on purpose: sessions are checked while the cookie is being read, before the
        // signed-in user is known, so every query names its user explicitly
        modelBuilder.Entity<UserSession>(s =>
        {
            s.Property(x => x.DeviceHash).HasMaxLength(64).IsRequired();
            s.Property(x => x.Device).HasMaxLength(60).IsRequired();
            s.Property(x => x.IpAddress).HasMaxLength(45);
            s.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            s.HasIndex(x => new { x.UserId, x.DeviceHash });
        });

        modelBuilder.Entity<AuditEntry>(a =>
        {
            // The table has a trigger that refuses UPDATE and DELETE (see the AddAuditLog migration).
            // Telling EF about it makes EF save new rows in a way that works with triggers.
            a.ToTable(t => t.HasTrigger(AuditEntry.AppendOnlyTrigger));
            a.Property(x => x.OwnerId).HasMaxLength(450).IsRequired();
            a.Property(x => x.ActorId).HasMaxLength(450);
            a.Property(x => x.Actor).HasMaxLength(20).IsRequired();
            a.Property(x => x.Action).HasMaxLength(40).IsRequired();
            a.Property(x => x.Target).HasMaxLength(200);
            a.Property(x => x.IpAddress).HasMaxLength(45);
            // No foreign key to the user on purpose: a history that vanishes with its account isn't much of a history
            a.HasIndex(x => new { x.OwnerId, x.Id });
            // The chain (Audit/AuditChain.cs). Hex text, so plain varchar. Each entry can be followed by only one
            // other, so two requests at the same moment can't fork the chain: the second one re-links (AuditLog).
            a.Property(x => x.PreviousHash).HasMaxLength(64).IsUnicode(false).IsRequired();
            a.Property(x => x.Hash).HasMaxLength(64).IsUnicode(false).IsRequired();
            a.HasIndex(x => new { x.OwnerId, x.PreviousHash }).IsUnique();
            a.HasQueryFilter(x => x.OwnerId == CurrentAccountId);
        });

        // No query filter on purpose: sign-in reads this before anyone is signed in, so every query names its account
        modelBuilder.Entity<TeamMember>(m =>
        {
            m.Property(x => x.Email).HasMaxLength(254).IsRequired();
            m.Property(x => x.Role).HasMaxLength(20).IsRequired();
            m.Property(x => x.InviteHash).HasMaxLength(64).IsUnicode(false);
            m.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            // NoAction: SQL Server allows only one cascade path from AspNetUsers to a table
            m.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            m.HasIndex(x => new { x.AccountId, x.Email }).IsUnique();                         // one invite per person per team
            m.HasIndex(x => x.UserId).IsUnique().HasFilter("[UserId] IS NOT NULL");         // one team per person
            m.HasIndex(x => x.InviteHash).IsUnique().HasFilter("[InviteHash] IS NOT NULL");
        });
    }

    // The app's lock on the audit log: edits and deletes are refused before they reach the database.
    // The database has its own lock too (the trigger), for anything that goes around the app.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RefuseAuditChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RefuseAuditChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    void RefuseAuditChanges()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit entries are append-only.");
    }
}