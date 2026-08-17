using System;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtMcp.Plugin
{
    public enum RevitCommandDocumentMode
    {
        ActiveUiDocument,
        BackgroundDocument,
        Either
    }

    public interface IRevitCommandCapabilities
    {
        RevitCommandDocumentMode DocumentMode { get; }
    }

    public static class RevitCommandContext
    {
        private static readonly AsyncLocal<Document> ExplicitDocument = new AsyncLocal<Document>();

        public static Document ResolveDocument(UIApplication application)
        {
            return ExplicitDocument.Value ?? application?.ActiveUIDocument?.Document;
        }

        public static UIDocument ResolveUiDocument(UIApplication application)
        {
            var uiDocument = application?.ActiveUIDocument;
            var explicitDocument = ExplicitDocument.Value;
            if (explicitDocument == null || uiDocument?.Document == explicitDocument)
                return uiDocument;
            return null;
        }

        public static IDisposable UseDocument(Document document)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            var previous = ExplicitDocument.Value;
            ExplicitDocument.Value = document;
            return new Scope(() => ExplicitDocument.Value = previous);
        }

        private sealed class Scope : IDisposable
        {
            private Action _dispose;

            public Scope(Action dispose)
            {
                _dispose = dispose;
            }

            public void Dispose()
            {
                var dispose = Interlocked.Exchange(ref _dispose, null);
                dispose?.Invoke();
            }
        }
    }
}
