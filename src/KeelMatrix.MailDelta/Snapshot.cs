using System.Collections;
using System.Collections.ObjectModel;

namespace KeelMatrix.MailDelta;

// ReadOnlyCollection normally publishes its backing list through ICollection.SyncRoot.
internal sealed class Snapshot<T>(IEnumerable<T> items) : ReadOnlyCollection<T>(items.ToArray()), ICollection
{
    object ICollection.SyncRoot => this;
}
