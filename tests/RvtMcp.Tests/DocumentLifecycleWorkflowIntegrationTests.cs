using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class DocumentLifecycleWorkflowIntegrationTests
    {
        private sealed class FakeHostAdapter : IDocumentLifecycleHostAdapter
        {
            internal int BridgePosts { get; private set; }
            internal int ClosePosts { get; private set; }
            internal int OpenCalls { get; private set; }
            internal object OpenResult { get; } = new object();

            public void PostBridge() => BridgePosts++;
            public void PostClose() => ClosePosts++;
            public object OpenAndActivate(string path)
            {
                OpenCalls++;
                return OpenResult;
            }
        }

        [Fact]
        public void Bridge_is_posted_exactly_once()
        {
            var host = new FakeHostAdapter();
            var workflow = new DocumentLifecycleWorkflow();

            Assert.True(workflow.TryPostBridge(host));
            Assert.False(workflow.TryPostBridge(host));
            Assert.Equal(1, host.BridgePosts);
        }

        [Fact]
        public void Close_does_not_complete_before_matching_document_closed_event()
        {
            var host = new FakeHostAdapter();
            var workflow = StartClose(host);

            Assert.Equal(DocumentLifecycleState.AwaitingRevitEvent, workflow.State);
            Assert.True(workflow.IsActive);
            Assert.True(workflow.ObserveClosing(42));
            Assert.False(workflow.ObserveClosed(41));
            Assert.Equal(DocumentLifecycleState.AwaitingRevitEvent, workflow.State);
            Assert.True(workflow.ObserveClosed(42));
            Assert.Equal(DocumentLifecycleState.Completed, workflow.State);
            Assert.False(workflow.IsActive);
        }

        [Fact]
        public void Active_transition_blocks_next_operation_until_terminal_state()
        {
            var workflow = StartClose(new FakeHostAdapter());
            Assert.True(workflow.IsActive);
            workflow.ObserveClosing(7);
            workflow.ObserveClosed(7);
            Assert.False(workflow.IsActive);
        }

        [Fact]
        public void Timeout_after_post_is_outcome_unknown_and_late_event_is_ignored()
        {
            var host = new FakeHostAdapter();
            var workflow = new DocumentLifecycleWorkflow();
            workflow.TryPostBridge(host);

            Assert.True(workflow.MarkOutcomeUnknown());
            Assert.Equal(DocumentLifecycleState.OutcomeUnknown, workflow.State);
            Assert.False(workflow.TryStartBridge());
            Assert.False(workflow.ObserveClosing(9));
            Assert.False(workflow.ObserveClosed(9));
            Assert.Equal(DocumentLifecycleState.OutcomeUnknown, workflow.State);
        }

        [Fact]
        public void Open_and_activate_completes_after_host_returns()
        {
            var host = new FakeHostAdapter();
            var workflow = new DocumentLifecycleWorkflow();
            workflow.TryPostBridge(host);
            workflow.TryStartBridge();

            var result = workflow.OpenAndActivate(host, @"C:\Models\A.rvt");

            Assert.Same(host.OpenResult, result);
            Assert.Equal(1, host.OpenCalls);
            Assert.Equal(DocumentLifecycleState.Completed, workflow.State);
        }

        private static DocumentLifecycleWorkflow StartClose(FakeHostAdapter host)
        {
            var workflow = new DocumentLifecycleWorkflow();
            Assert.True(workflow.TryPostBridge(host));
            Assert.True(workflow.TryStartBridge());
            Assert.True(workflow.TryPostClose(host));
            Assert.Equal(1, host.ClosePosts);
            return workflow;
        }
    }
}
