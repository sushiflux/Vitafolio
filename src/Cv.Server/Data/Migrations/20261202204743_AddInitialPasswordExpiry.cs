using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cv.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261202204743_AddInitialPasswordExpiry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "InitialPasswordSetAt",
            table: "users",
            type: "TEXT",
            nullable: true);

        // Accounts that already wait for their own password get the full lifetime from now on: their real start is unknown, and a
        // flagged account without a timestamp would count as expired (Accounts.InitialPasswordExpired fails closed). CURRENT_TIMESTAMP
        // is UTC in the "yyyy-MM-dd HH:mm:ss" form EF Core reads back.
        migrationBuilder.Sql("UPDATE \"users\" SET \"InitialPasswordSetAt\" = CURRENT_TIMESTAMP WHERE \"MustChangePassword\" = 1;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "InitialPasswordSetAt",
            table: "users");
    }
}
