using System;
using System.Collections.Generic;
using EFT;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;

namespace soloSquadmate
{
    /// <summary>
    /// Draws a through-walls outline around the companion using EFT's own built-in
    /// highlight shader (the same one the game uses for quest items etc), found via
    /// Shader.Find rather than a custom-compiled asset bundle.
    /// </summary>
    internal sealed class CompanionHighlight
    {
        public static readonly CompanionHighlight Instance = new CompanionHighlight();

        private const string NativeMaterialName = "Hidden_HighLightMesh";
        private const string NativeShaderName = "Hidden/HighLightMesh";
        private const int NativeAlwaysPass = 3;
        private const int NativeCompositePass = 4;

        private static readonly int ColorProperty = Shader.PropertyToID("_Color");
        private static readonly int OffsetProperty = Shader.PropertyToID("_Offset");
        private static readonly int MaskTextureProperty = Shader.PropertyToID("_MaskRT");
        private static readonly int FinalTextureProperty = Shader.PropertyToID("_FinalRT");

        private const float LineWidth = 1.5f;
        private static readonly Color HighlightColor = Color.cyan;

        private readonly List<Renderer> _rendererBuffer = new List<Renderer>();
        private readonly HashSet<Renderer> _seenRenderers = new HashSet<Renderer>();

        /// <summary>
        /// Scratch space for one body's renderers. A field rather than a local because
        /// RefreshTargets runs every frame: allocating it there produced a garbage list per frame
        /// per raid, which is exactly the kind of steady allocation that turns into periodic GC
        /// hitches. The other two buffers were already fields; this one was missed.
        /// </summary>
        private readonly List<Renderer> _bodyRenderers = new List<Renderer>();

        private Camera? _mainCamera;
        private CommandBuffer? _commandBuffer;
        private Material? _highlightMaterial;
        private RenderTexture? _maskTexture;
        private bool _loadFailureLogged;

        public void Render(IReadOnlyList<BotOwner> companions)
        {
            if (companions == null || companions.Count == 0 || !Plugin.HighlightCompanion.Value)
            {
                ClearRenderTargets();
                return;
            }

            if (!EnsureInitialized())
            {
                return;
            }

            UpdateCameraAttachment();
            _commandBuffer!.Clear();

            RefreshTargets(companions);
            if (_mainCamera == null || _rendererBuffer.Count == 0 || !EnsureMaskTexture())
            {
                return;
            }

            int pixelWidth = Mathf.Max(1, _mainCamera.pixelWidth);
            int pixelHeight = Mathf.Max(1, _mainCamera.pixelHeight);
            Vector4 outlineOffset = new Vector4(LineWidth / pixelWidth, LineWidth / pixelHeight, 0f, 0f);

            _highlightMaterial!.SetColor(ColorProperty, HighlightColor);
            _highlightMaterial.SetVector(OffsetProperty, outlineOffset);

            _commandBuffer.SetRenderTarget(_maskTexture);
            _commandBuffer.ClearRenderTarget(false, true, Color.black);

            for (int i = 0; i < _rendererBuffer.Count; i++)
            {
                Renderer renderer = _rendererBuffer[i];
                if (renderer == null || !renderer.enabled)
                {
                    continue;
                }

                Mesh? mesh = (renderer as SkinnedMeshRenderer)?.sharedMesh ??
                             renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null)
                {
                    continue;
                }

                for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
                {
                    _commandBuffer.DrawRenderer(renderer, _highlightMaterial, subMesh, NativeAlwaysPass);
                }
            }

            _commandBuffer.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            _commandBuffer.GetTemporaryRT(FinalTextureProperty, -1, -1);
            _commandBuffer.Blit(BuiltinRenderTextureType.CameraTarget, FinalTextureProperty, _highlightMaterial, NativeCompositePass);
            _commandBuffer.Blit(FinalTextureProperty, BuiltinRenderTextureType.CameraTarget);
            _commandBuffer.ReleaseTemporaryRT(FinalTextureProperty);
        }

        private void RefreshTargets(IReadOnlyList<BotOwner> companions)
        {
            _rendererBuffer.Clear();
            _seenRenderers.Clear();

            foreach (BotOwner companion in companions)
            {
                if (companion == null || companion.IsDead)
                {
                    continue;
                }

                // Not `companion.GetPlayer?.PlayerBody`. C#'s ?. tests for real null, but a
                // destroyed Unity object is not real-null - only UnityEngine.Object's overloaded
                // == reports it as such. This runs every frame including through raid teardown,
                // and it ends in renderer.isVisible, which is native. Getting this wrong is how
                // 0.3.0 crashed EFT on raid end with an access violation in UnityPlayer.dll.
                Player player = companion.GetPlayer;
                if (player == null)
                {
                    continue;
                }

                PlayerBody? playerBody = player.PlayerBody;
                if (playerBody == null)
                {
                    continue;
                }

                _bodyRenderers.Clear();
                playerBody.GetRenderersNonAlloc(_bodyRenderers);
                foreach (Renderer renderer in _bodyRenderers)
                {
                    if (renderer != null && renderer.enabled && renderer.isVisible && _seenRenderers.Add(renderer))
                    {
                        _rendererBuffer.Add(renderer);
                    }
                }
            }
        }

        private bool EnsureInitialized()
        {
            if (_commandBuffer != null && _highlightMaterial != null)
            {
                return true;
            }

            Material? sourceMaterial = FindNativeHighlightMaterial();
            Shader? shader = sourceMaterial?.shader ?? Shader.Find(NativeShaderName);
            if (shader == null)
            {
                if (!_loadFailureLogged)
                {
                    _loadFailureLogged = true;
                    Plugin.Log?.LogWarning($"[SoloSquadmate] Companion outline unavailable: EFT shader '{NativeShaderName}' was not found.");
                }

                return false;
            }

            _highlightMaterial = sourceMaterial != null
                ? new Material(sourceMaterial)
                : new Material(shader);
            _highlightMaterial.name = "SoloSquadmate Companion Highlight";
            _highlightMaterial.hideFlags = HideFlags.HideAndDontSave;

            _commandBuffer = new CommandBuffer { name = "SoloSquadmate Companion Highlight" };
            _loadFailureLogged = false;
            return true;
        }

        private static Material? FindNativeHighlightMaterial()
        {
            Material[] materials = Resources.FindObjectsOfTypeAll<Material>();
            foreach (Material material in materials)
            {
                if (material != null &&
                    material.name == NativeMaterialName &&
                    material.shader != null &&
                    material.shader.name == NativeShaderName)
                {
                    return material;
                }
            }

            return null;
        }

        private bool EnsureMaskTexture()
        {
            int width = Mathf.Max(1, Screen.width);
            int height = Mathf.Max(1, Screen.height);
            if (_maskTexture != null && _maskTexture.width == width && _maskTexture.height == height)
            {
                return true;
            }

            DestroyMaskTexture();
            _maskTexture = new RenderTexture(width, height, 0, RenderTextureFormat.R8)
            {
                name = "SoloSquadmate Companion Highlight Mask",
                hideFlags = HideFlags.HideAndDontSave
            };
            _maskTexture.Create();
            if (!_maskTexture.IsCreated())
            {
                DestroyMaskTexture();
                return false;
            }

            _highlightMaterial!.SetTexture(MaskTextureProperty, _maskTexture);
            return true;
        }

        private void UpdateCameraAttachment()
        {
            if (_commandBuffer == null)
            {
                return;
            }

            Camera? nextCamera = Camera.main;
            if (_mainCamera == nextCamera)
            {
                return;
            }

            DetachCamera();
            _mainCamera = nextCamera;
            if (_mainCamera != null)
            {
                _mainCamera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, _commandBuffer);
                _mainCamera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, _commandBuffer);
            }
        }

        private void DetachCamera()
        {
            if (_mainCamera != null && _commandBuffer != null)
            {
                _mainCamera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, _commandBuffer);
            }

            _mainCamera = null;
        }

        private void ClearRenderTargets()
        {
            _commandBuffer?.Clear();
            _rendererBuffer.Clear();
            _seenRenderers.Clear();
        }

        private void DestroyMaskTexture()
        {
            if (_maskTexture == null)
            {
                return;
            }

            _maskTexture.Release();
            UnityEngine.Object.Destroy(_maskTexture);
            _maskTexture = null;
        }

        public void Reset()
        {
            ClearRenderTargets();
            DetachCamera();
            DestroyMaskTexture();

            if (_highlightMaterial != null)
            {
                UnityEngine.Object.Destroy(_highlightMaterial);
                _highlightMaterial = null;
            }

            _commandBuffer?.Release();
            _commandBuffer = null;
        }
    }
}
