using System;
using System.Collections.Generic;
using HMUI;
using UnityEngine;
using UnityEngine.UI;

namespace BoardX.Images;

internal sealed class ImageBinding : MonoBehaviour, IMeshModifier
{
    private ImageView _view = null!;
    private ImageLease? _lease;
    private ImageResource? _display;
    private readonly List<Vector4> _legacyUvs = new();
    private Vector2 _offset;
    private float _scale = 1;

    internal static ImageBinding Attach(ImageView view) =>
        view.GetComponent<ImageBinding>() ?? view.gameObject.AddComponent<ImageBinding>();

    private void Awake() => _view = GetComponent<ImageView>();

    // Transfers ownership of the lease to the binding.
    internal void Bind(ImageLease? lease)
    {
        if (ReferenceEquals(_lease, lease)) return;
        Unsubscribe();
        _lease?.Dispose();
        _lease = lease;
        if (isActiveAndEnabled) Subscribe();
        else _view.sprite = null;
    }

    private void OnEnable() => Subscribe();
    private void OnDisable() => Unsubscribe();
    private void OnDestroy() => Bind(null);

    private void Subscribe()
    {
        _display = _lease?.Resource;
        if (_display != null)
        {
            _display.Displays++;
            _display.Changed += Refresh;
        }
        Refresh();
    }

    private void Unsubscribe()
    {
        if (_display == null) return;
        _display.Changed -= Refresh;
        _display.Displays--;
        _display = null;
    }

    private void Refresh()
    {
        var image = _display;
        var sprite = image is { Revoked: false } ? image.Sprites[image.Frame / 25] : null;
        _offset = Vector2.zero;
        _scale = 1;
        if (image?.Plan.Route == Core.ImageRoute.Animated && sprite != null)
        {
            var tile = image.Frame % 25;
            var cell = sprite.texture.width / 5;
            _scale = (cell - 4f) / sprite.texture.width;
            _offset = new Vector2(tile % 5 * cell + 2, tile / 5 * cell + 2) / sprite.texture.width;
        }
        if (_view.sprite != sprite) _view.sprite = sprite;
        else _view.SetVerticesDirty();
    }

    public void ModifyMesh(VertexHelper vertices)
    {
        if (_scale == 1) return;
        var vertex = new UIVertex();
        for (var i = 0; i < vertices.currentVertCount; i++)
        {
            vertices.PopulateUIVertex(ref vertex, i);
            vertex.uv0 = TransformUv(vertex.uv0);
            vertices.SetUIVertex(vertex, i);
        }
    }

    public void ModifyMesh(Mesh mesh)
    {
        if (_scale == 1) return;
        mesh.GetUVs(0, _legacyUvs);
        for (var i = 0; i < _legacyUvs.Count; i++) _legacyUvs[i] = TransformUv(_legacyUvs[i]);
        mesh.SetUVs(0, _legacyUvs);
    }

    private Vector4 TransformUv(Vector4 uv)
    {
        uv.x = _offset.x + uv.x * _scale;
        uv.y = _offset.y + uv.y * _scale;
        return uv;
    }
}
