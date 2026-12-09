using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class SqlOutlineView : UserControl
{
    private readonly SqlOutlineTreeAdapter _treeAdapter = new();

    public SqlOutlineView()
    {
        InitializeComponent();
        Initialized += (_, _) => AttachToViewModel();
        DataContextChanged += (_, _) => AttachToViewModel();
        DetachedFromVisualTree += (_, _) => _treeAdapter.Detach();
    }

    private void AttachToViewModel()
    {
        if (DataContext is SqlOutlineViewModel viewModel)
        {
            _treeAdapter.Attach(OutlineTree, viewModel);
        }
        else
        {
            _treeAdapter.Detach();
        }
    }
}
