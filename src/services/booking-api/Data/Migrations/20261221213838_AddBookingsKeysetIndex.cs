using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace booking_api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingsKeysetIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_Date_CreatedAt_Id_Desc" ON "Bookings" ("Date" DESC, "CreatedAt" DESC, "Id" DESC);""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_Date_CreatedAt_Id_Desc";""");
        }
    }
}
