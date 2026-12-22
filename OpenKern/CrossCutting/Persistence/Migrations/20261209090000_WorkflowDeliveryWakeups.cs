using Microsoft.EntityFrameworkCore.Migrations;

namespace OpenKern.CrossCutting.Persistence.Migrations;

public partial class WorkflowDeliveryWakeups : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION wake_workflow_delivery() RETURNS trigger LANGUAGE plpgsql AS $wake$
            BEGIN
                PERFORM pg_notify('openkern_workflow', TG_TABLE_NAME);
                RETURN NULL;
            END;
            $wake$;

            CREATE TRIGGER check_enqueued AFTER INSERT ON transition_checks
                FOR EACH STATEMENT EXECUTE FUNCTION wake_workflow_delivery();
            CREATE TRIGGER check_rescheduled AFTER UPDATE ON transition_checks
                FOR EACH ROW WHEN (NOT NEW.accepted AND
                    (OLD.accepted OR NEW.available_at < OLD.available_at))
                EXECUTE FUNCTION wake_workflow_delivery();

            CREATE TRIGGER notification_enqueued AFTER INSERT ON revision_notifications
                FOR EACH STATEMENT EXECUTE FUNCTION wake_workflow_delivery();
            CREATE TRIGGER notification_rescheduled AFTER UPDATE ON revision_notifications
                FOR EACH ROW WHEN (NEW.available_at < OLD.available_at
                    OR NEW.skipped_at IS DISTINCT FROM OLD.skipped_at
                    OR NEW.acknowledged_at IS DISTINCT FROM OLD.acknowledged_at)
                EXECUTE FUNCTION wake_workflow_delivery();

            CREATE TRIGGER deadline_scheduled AFTER INSERT OR UPDATE OF deadline ON transition_attempts
                FOR EACH ROW WHEN (NEW.status = 'pending' AND NEW.deadline IS NOT NULL)
                EXECUTE FUNCTION wake_workflow_delivery();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER deadline_scheduled ON transition_attempts;
            DROP TRIGGER notification_rescheduled ON revision_notifications;
            DROP TRIGGER notification_enqueued ON revision_notifications;
            DROP TRIGGER check_rescheduled ON transition_checks;
            DROP TRIGGER check_enqueued ON transition_checks;
            DROP FUNCTION wake_workflow_delivery();
            """);
    }
}
