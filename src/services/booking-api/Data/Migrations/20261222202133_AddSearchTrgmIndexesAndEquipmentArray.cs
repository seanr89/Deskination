using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSearchTrgmIndexesAndEquipmentArray : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");

                migrationBuilder.Sql(
                    """
                    DO $$
                    BEGIN
                        IF EXISTS (
                            SELECT 1
                            FROM information_schema.columns
                            WHERE table_schema = current_schema()
                              AND table_name = 'Desks'
                              AND column_name = 'Equipment'
                              AND data_type <> 'ARRAY'
                        ) THEN
                            CREATE OR REPLACE FUNCTION deskination_json_text_to_text_array(raw text)
                            RETURNS text[]
                            LANGUAGE sql
                            AS $fn$
                                SELECT CASE
                                    WHEN raw IS NULL OR btrim(raw) = '' THEN ARRAY[]::text[]
                                    WHEN jsonb_typeof(raw::jsonb) = 'array' THEN COALESCE(
                                        (
                                            SELECT array_agg(elem ORDER BY ord)
                                            FROM jsonb_array_elements_text(raw::jsonb) WITH ORDINALITY AS t(elem, ord)
                                        ),
                                        ARRAY[]::text[]
                                    )
                                    ELSE ARRAY[]::text[]
                                END;
                            $fn$;

                            ALTER TABLE "Desks"
                            ALTER COLUMN "Equipment" TYPE text[]
                            USING deskination_json_text_to_text_array("Equipment");

                            DROP FUNCTION IF EXISTS deskination_json_text_to_text_array(text);
                        END IF;
                    END $$;
                    """);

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

                // Desks pg_trgm GIN indexes
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_Code_Trgm" ON "Desks" USING gin ("Code" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_Name_Trgm" ON "Desks" USING gin ("Name" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_DesignatedUserName_Trgm" ON "Desks" USING gin ("DesignatedUserName" gin_trgm_ops) WHERE "DesignatedUserName" IS NOT NULL;""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_DesignatedDepartment_Trgm" ON "Desks" USING gin ("DesignatedDepartment" gin_trgm_ops) WHERE "DesignatedDepartment" IS NOT NULL;""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Desks_Equipment_Trgm" ON "Desks" USING gin (deskination_equipment_text("Equipment") gin_trgm_ops);""");

                // Bookings pg_trgm GIN indexes
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Bookings_UserName_Trgm" ON "Bookings" USING gin ("UserName" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Bookings_DeskCode_Trgm" ON "Bookings" USING gin ("DeskCode" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Bookings_UserDepartment_Trgm" ON "Bookings" USING gin ("UserDepartment" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Bookings_LocationName_Trgm" ON "Bookings" USING gin ("LocationName" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Bookings_ApprovalReason_Trgm" ON "Bookings" USING gin ("ApprovalReason" gin_trgm_ops) WHERE "ApprovalReason" IS NOT NULL;""");

                // Users pg_trgm GIN indexes
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Users_Name_Trgm" ON "Users" USING gin ("Name" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Users_Email_Trgm" ON "Users" USING gin ("Email" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Users_Department_Trgm" ON "Users" USING gin ("Department" gin_trgm_ops);""");
                migrationBuilder.Sql(
                    """CREATE INDEX IF NOT EXISTS "IX_Users_JobTitle_Trgm" ON "Users" USING gin ("JobTitle" gin_trgm_ops);""");
            }

            migrationBuilder.Sql(
                """CREATE INDEX IF NOT EXISTS "IX_Users_Department_Lower" ON "Users" (LOWER("Department"));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """DROP INDEX IF EXISTS "IX_Users_Department_Lower";""");

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Users_JobTitle_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Users_Department_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Users_Email_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Users_Name_Trgm";""");

                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Bookings_ApprovalReason_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Bookings_LocationName_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Bookings_UserDepartment_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Bookings_DeskCode_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Bookings_UserName_Trgm";""");

                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_Equipment_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_DesignatedDepartment_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_DesignatedUserName_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_Name_Trgm";""");
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_Desks_Code_Trgm";""");

                migrationBuilder.Sql("""DROP FUNCTION IF EXISTS deskination_equipment_text(text[]);""");

                migrationBuilder.Sql(
                    """
                    DO $$
                    BEGIN
                        IF EXISTS (
                            SELECT 1
                            FROM information_schema.columns
                            WHERE table_schema = current_schema()
                              AND table_name = 'Desks'
                              AND column_name = 'Equipment'
                              AND data_type = 'ARRAY'
                        ) THEN
                            ALTER TABLE "Desks"
                            ALTER COLUMN "Equipment" TYPE text
                            USING COALESCE(to_jsonb("Equipment")::text, '[]');
                        END IF;
                    END $$;
                    """);
            }
        }
    }
}
