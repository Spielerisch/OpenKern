using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

namespace OpenKern.Mcp;

internal sealed class ToolCatalog
{
    private const int MaxBytes = 256 * 1024;
    private sealed record Entry(Tool Tool, Func<JsonElement, CancellationToken, Task<JsonElement>> Invoke);
    private readonly Dictionary<string, Entry> tools = [];
    private readonly TimeSpan timeout;
    private readonly Queue<long> starts = [];
    private int active;

    internal ToolCatalog(OpenKernApi api, TimeSpan timeout, bool writes, bool proposals)
    {
        this.timeout = timeout;
        var workspace = new WorkspaceTools(api);
        Add<NoArguments, WorkspaceList>("list_workspaces",
            "List accessible active workspaces, IDs and current workspace actions.", workspace.List);
        Add<Workspace, WorkspaceDescription>("describe_workspace",
            "List visible types with canBrowse/canCreate and runnable saved views.", workspace.Describe);
        Add<DescribeType, TypeDescription>("describe_document_type",
            "Inspect readable fields, reference targets, constraints and states. For creation use forCreate=true " +
            "and optionally supply proposed fields to discover conditional inputs.", workspace.DescribeType);
        Add<Query, Results>("query_documents",
            "Page active documents (offset 0, limit 1–50). Choose a viewId OR a typeId with optional columns, " +
            "sort {field,direction: asc|desc} and filter {match: all|any,conditions:[{field,operator,value}]}. " +
            "Use system='state' instead of field for states. Operators include equals, contains, lessThan, between, in. " +
            "Optional text searches configured fields and numbers. Use get_document for actions.", workspace.Query);
        Add<Document, DocumentView>("get_document",
            "Read visible fields, reference labels, revision and capabilities. Check editableFields, pending and " +
            "transitions with targets, requiredFields and requiresCheck before writing.", workspace.Read);
        Add<Incoming, Links>("get_incoming",
            "Discover relationships pointing to this document. Supply ownerType and field ID together to page " +
            "readable owners (offset 0, limit 1–50).", workspace.Incoming);
        Add<History, DocumentHistoryPage>(
            "get_document_history", "Read authorized revisions newest first (limit 1–20). Pass nextBefore as before " +
            "for the next page. Current permissions apply.", workspace.History);
        Add<Workspace, ActiveDefinition>(
            "get_definition", "Read the full active definition and version for configuration review only. " +
            "Requires readDefinition. For ordinary data tasks use describe_workspace.", workspace.Definition);
        Add<Change, DefinitionChangePreview>(
            "preview_definition_change", "Validate a complete definition against the active baseVersion and " +
            "preview impact without saving. Requires readDefinition and editDefinition. Preserve permissions.",
            workspace.Preview);
        if (writes)
        {
            Add<Create, DocumentWriteResult>("create_document",
                "Create from field IDs and values. Check the create form first. Use a fresh UUID requestId.",
                workspace.Create, write: true);
            Add<Update, DocumentWriteResult>("update_document",
                "Patch only changed editable fields. Null clears a value. Reference sets replace the entire set. " +
                "Use the observed expectedRevision and a fresh UUID requestId.", workspace.Update, write: true, destructive: true);
            Add<TransitionRequest, DocumentWriteResult>("execute_transition",
                "Run an available transition ID with optional edits, observed expectedRevision and fresh UUID requestId. " +
                "Status 202 means pending external review. Re-read the document.", workspace.Transition,
                write: true, destructive: true);
        }
        if (proposals)
            Add<Change, ProposalStaged>(
                "propose_definition_change", "Submit a complete previewed definition with unchanged permissions for " +
                "human review. Does not activate. No automatic retry.", workspace.Propose, write: true, idempotent: false);
    }

    private void Add<TInput, TOutput>(string name, string description, Func<TInput, CancellationToken, Task<TOutput>> run,
        bool write = false, bool destructive = false, bool idempotent = true)
    {
        var tool = new Tool
        {
            Name = name,
            Description = description,
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = !write, DestructiveHint = destructive, IdempotentHint = idempotent, OpenWorldHint = true
            },
            InputSchema = ToolSchemas.Input<TInput>(),
            OutputSchema = ToolSchemas.Output<TOutput>()
        };
        tools.Add(name, new Entry(tool, async (args, ct) =>
        {
            var result = await run(ToolSchemas.Read<TInput>(args), ct);
            return JsonSerializer.SerializeToElement(result, ToolSchemas.Responses);
        }));
    }

    internal ListToolsResult List() => new() { Tools = tools.Values.Select(e => e.Tool).ToArray() };

    // One local client per process. Reject excess work immediately without queuing writes.
    private bool TryStart()
    {
        lock (starts)
        {
            var now = Environment.TickCount64;
            while (starts.TryPeek(out var oldest) && now - oldest >= 10000) starts.Dequeue();
            if (active >= 8 || starts.Count >= 60) return false;
            starts.Enqueue(now);
            active++;
            return true;
        }
    }

    internal async ValueTask<CallToolResult> CallAsync(CallToolRequestParams request, CancellationToken ct)
    {
        if (!tools.TryGetValue(request.Name, out var entry))
            throw new McpProtocolException("Unknown or disabled tool.", McpErrorCode.InvalidParams);

        if (!TryStart())
            return Error(new("rate_limited", "Too many calls. Wait for active calls to finish and try again later."));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request.Arguments ?? new Dictionary<string, JsonElement>());
            if (bytes.Length > MaxBytes) return Error(new("input_too_large", "Limit arguments to 256 KiB."));
            var result = await entry.Invoke(JsonSerializer.Deserialize<JsonElement>(bytes), deadline.Token);
            return Result(result, false);
        }
        catch (ToolException ex)
        {
            return Error(ex.Failure);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error(new("timeout", "OpenKern timed out. Check write outcomes before retrying."));
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return TooLarge();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Error(new("unavailable", "Could not reach OpenKern. Check connectivity and any pending write."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(new("invalid_response", "Could not process the OpenKern response. Check the API version."));
        }
        finally
        {
            lock (starts) active--;
        }
    }

    private static CallToolResult TooLarge() =>
        Error(new("result_too_large", "Result exceeds the size limit. Select fewer fields or reduce the page size."));

    private static CallToolResult Error(Failure failure) =>
        Result(JsonSerializer.SerializeToElement(failure, JsonSerializerOptions.Web), true);

    private static CallToolResult Result(JsonElement value, bool error)
    {
        var text = value.GetRawText();
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes) return TooLarge();
        return new CallToolResult
        {
            IsError = error,
            StructuredContent = value,
            Content = [new TextContentBlock { Text = text }]
        };
    }
}
