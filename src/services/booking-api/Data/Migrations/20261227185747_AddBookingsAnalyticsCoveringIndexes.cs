using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingsAnalyticsCoveringIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(
                    """
                    CREATE INDEX IF NOT EXISTS "IX_Bookings_LocationId_Date_Analytics"
                    ON "Bookings" ("LocationId", "Date")
                    INCLUDE ("Status", "DeskId", "Slot");
                    """);

                migrationBuilder.Sql(
                    """
                    CREATE INDEX IF NOT EXISTS "IX_Bookings_UserId_Date_Analytics"
                    ON "Bookings" ("UserId", "Date")
                    INCLUDE ("Status", "DeskId", "DeskCode", "DeskName", "Slot");
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(
                    """DROP INDEX IF EXISTS "IX_Bookings_UserId_Date_Analytics";""");

                migrationBuilder.Sql(
                    """DROP INDEX IF EXISTS "IX_Bookings_LocationId_Date_Analytics";""");
            }
        }
    }
}
