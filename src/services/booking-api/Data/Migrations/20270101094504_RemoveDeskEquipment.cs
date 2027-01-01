using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveDeskEquipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_Equipment_Trgm";""");
                migrationBuilder.Sql("""DROP FUNCTION IF EXISTS deskination_equipment_text(text[]);""");
            }

            migrationBuilder.DropColumn(
                name: "Equipment",
                table: "Desks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Equipment",
                table: "Desks",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql(
                    """
                    CREATE OR REPLACE FUNCTION deskination_equipment_text(equipment text[])
                    RETURNS text
                    LANGUAGE sql
                    IMMUTABLE
                    STRICT
                    AS $$
                        SELECT array_to_string(equipment, E'\n');
                    $$;
                    """);

                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_Equipment_Trgm" ON "Desks" USING gin (deskination_equipment_text("Equipment") gin_trgm_ops);""");
            }
        }
    }
}
