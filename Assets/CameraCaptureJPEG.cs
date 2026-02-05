using System;
using UnityEngine;

public class CameraCaptureJPEG : MonoBehaviour
{
    public bool IsCaptureEnable = false;
    public Camera _camera;
    public int resWidth;
    public int resHeight;
    public byte[] jpg;

    void Start()
    {
        this._camera = GetComponent<Camera>();
    }

    private void FixedUpdate()
    {
        if (this.IsCaptureEnable)
        {
            this.jpg = getJPGFromCurrentCamera();
            this.IsCaptureEnable = false;
        }
    }

    public byte[] getCapturedJpegImage()
    {
        this.IsCaptureEnable = true;
        while (this.IsCaptureEnable)
        {
            if (this.jpg != null)
            {
                return this.jpg;
            }
        }
        return null;
    }

    private byte[] getJPGFromCurrentCamera()
    {
        try
        {
            RenderTexture rt = new RenderTexture(resWidth, resHeight, 24);
            _camera.targetTexture = rt;

            Texture2D screenShot = new Texture2D(resWidth, resHeight, TextureFormat.RGBA32, false);
            _camera.Render();

            RenderTexture.active = rt;
            screenShot.ReadPixels(new Rect(0, 0, resWidth, resHeight), 0, 0);
            _camera.targetTexture = null;
            RenderTexture.active = null;
            Destroy(rt);

            byte[] bytes = screenShot.EncodeToJPG();
            return bytes;
        }
        catch (Exception e)
        {
            return null;
        }
    }
}
