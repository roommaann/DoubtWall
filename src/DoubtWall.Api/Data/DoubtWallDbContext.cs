using DoubtWall.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DoubtWall.Api.Data;

/// <summary>
/// EF Core SQLite context with the 3 core tables: Users, Sessions, Doubts.
/// </summary>
public class DoubtWallDbContext(DbContextOptions<DoubtWallDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Doubt> Doubts => Set<Doubt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(u => u.Id);
            entity.HasIndex(u => u.Username).IsUnique();
        });

        modelBuilder.Entity<Session>(entity =>
        {
            entity.ToTable("Sessions");
            entity.HasKey(s => s.Id);
            entity.HasIndex(s => s.JoinCode).IsUnique();
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(s => s.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Doubt>(entity =>
        {
            entity.ToTable("Doubts");
            entity.HasKey(d => d.Id);
            entity.HasIndex(d => new { d.SessionId, d.IsAnswered, d.UpvoteCount });
            entity.HasOne<Session>()
                .WithMany()
                .HasForeignKey(d => d.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(d => d.AuthorUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
