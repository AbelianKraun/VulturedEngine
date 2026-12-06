using System.Numerics;

namespace Vultured;

/// <summary>History for one viewport. Invalidates when a slot is reused for another view or skips a frame.</summary>
internal struct ViewMotionHistory
{
    private object? _view;
    private Camera? _camera;
    private ulong _frame, _generation;
    private Matrix4x4 _projection, _viewProjection;

    internal (Matrix4x4 Previous, bool Valid) Advance(object view, Camera camera, ulong frame, ulong generation,
        in Matrix4x4 projection, in Matrix4x4 viewProjection)
    {
        var valid = ReferenceEquals(view, _view) && ReferenceEquals(camera, _camera)
            && frame == _frame + 1 && generation == _generation && projection == _projection;
        var previous = valid ? _viewProjection : viewProjection;
        _view = view;
        _camera = camera;
        _frame = frame;
        _generation = generation;
        _projection = projection;
        _viewProjection = viewProjection;
        return (previous, valid);
    }
}
