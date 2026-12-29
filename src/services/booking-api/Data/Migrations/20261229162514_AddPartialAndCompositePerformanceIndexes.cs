using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPartialAndCompositePerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Users_Role" ON "Users" ("Role");""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Desks_DesignatedUserId" ON "Desks" ("DesignatedUserId") WHERE "DesignatedUserId" IS NOT NULL;""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Desks_LocationId_Status" ON "Desks" ("LocationId", "Status");""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_DeskId_Date_Active" ON "Bookings" ("DeskId", "Date") WHERE "Status" <> 'Cancelled' AND "Status" <> 'Rejected';""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_UserId_Date_Active" ON "Bookings" ("UserId", "Date") WHERE "Status" <> 'Cancelled' AND "Status" <> 'Rejected';""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_LocationId_Date_Active" ON "Bookings" ("LocationId", "Date") WHERE "Status" <> 'Cancelled' AND "Status" <> 'Rejected';""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_LocationId_FloorId_Date_Active" ON "Bookings" ("LocationId", "FloorId", "Date") WHERE "Status" <> 'Cancelled' AND "Status" <> 'Rejected';""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_PendingApproval_Date_CreatedAt" ON "Bookings" ("Date" DESC, "CreatedAt" DESC, "Id" DESC) WHERE "Status" = 'PendingApproval';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_PendingApproval_Date_CreatedAt";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_LocationId_FloorId_Date_Active";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_LocationId_Date_Active";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_UserId_Date_Active";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_DeskId_Date_Active";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Desks_LocationId_Status";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Desks_DesignatedUserId";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Users_Role";""");
        }
    }
}
