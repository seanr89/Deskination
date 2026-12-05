using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class OptimizeIndexesAndJsonbFloors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(
                    """ALTER TABLE "Locations" ALTER COLUMN "Floors" TYPE jsonb USING "Floors"::jsonb;""");
                migrationBuilder.Sql(
                    """UPDATE "Users" SET "Email" = LOWER(BTRIM("Email"));""");
                migrationBuilder.Sql(
                    """UPDATE "Bookings" SET "UserEmail" = LOWER(BTRIM("UserEmail"));""");
            }
            else
            {
                migrationBuilder.AlterColumn<string>(
                    name: "Floors",
                    table: "Locations",
                    type: "jsonb",
                    nullable: false,
                    oldClrType: typeof(string),
                    oldType: "text");
                migrationBuilder.Sql(
                    """UPDATE "Users" SET "Email" = LOWER(TRIM("Email"));""");
                migrationBuilder.Sql(
                    """UPDATE "Bookings" SET "UserEmail" = LOWER(TRIM("UserEmail"));""");
            }

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_Date" ON "Bookings" ("Date");""");

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Bookings_LocationId_Date" ON "Bookings" ("LocationId", "Date");""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_Date";""");

            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Bookings_LocationId_Date";""");

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(
                    """ALTER TABLE "Locations" ALTER COLUMN "Floors" TYPE text USING "Floors"::text;""");
            }
            else
            {
                migrationBuilder.AlterColumn<string>(
                    name: "Floors",
                    table: "Locations",
                    type: "text",
                    nullable: false,
                    oldClrType: typeof(string),
                    oldType: "jsonb");
            }
        }
    }
}
