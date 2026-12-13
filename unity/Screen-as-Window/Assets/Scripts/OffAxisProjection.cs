using UnityEngine;

[RequireComponent(typeof(Camera))] // This script requires that the GameObject it is attached to has a Camera component. If it doesn't, Unity will automatically add one when you attach this script.
public class OffAxisProjection : MonoBehaviour
{
    //public string myName = "none";
    public float screenWidth = 286.5f;
    // Height follows the Game view's aspect (macOS can make it shorter than the 179 mm screen),
    // the same rule as ScreenMarkerOverlay.WindowHeightMm, so markers and rendering agree.

    private Camera cam;
    
    // Awake is called once before the first execution of Update after the MonoBehaviour is created
    void Awake()
    {
        //Debug.Log("I am alive and my name is " + myName);
        //Debug.Log("Screen size: " + screenWidth + " x " + screenHeight);
        this.cam = GetComponent<Camera>(); // get the camera component attached to this game object
    


    }

    // LateUpdate is called once per frame
    void LateUpdate()
    {
        // take the eye position from the this camera and use it to calculate the off-axis projection matrix
        Vector3 eyePosition = transform.position; // get the position of the this camera
        
        float d = - eyePosition.z; // distance from the eye to the screen (assuming the screen is at z=0)
        if (d <= 0)
        {
            Debug.LogError("Eye position is behind the screen");
            return;
        }

        float n = cam.nearClipPlane; // get the near clip plane from the this camera
        float f = cam.farClipPlane; // get the far clip plane from the this camera

        float screenHeight = screenWidth * cam.pixelHeight / cam.pixelWidth;
        float n_dived_d = n / d; // calculate the ratio of near clip plane to distance from eye to screen
        float l = (-screenWidth / 2 - eyePosition.x) * n_dived_d; // left
        float r = (screenWidth / 2 - eyePosition.x) * n_dived_d; // right
        float b = (-screenHeight / 2 - eyePosition.y) * n_dived_d; // bottom
        float t = (screenHeight / 2 - eyePosition.y) * n_dived_d; // top

        // print l, r, b, t for debugging
        //Debug.Log("l: " + l + ", r: " + r + ", b: " + b + ", t: " + t);

                // Off-axis projection matrix (OpenGL convention, Unity camera looks down -z)
        Matrix4x4 P = Matrix4x4.zero;

        P.m00 = 2f * n / (r - l);        // row 0, col 0: x scale
        P.m02 = (r + l) / (r - l);       // row 0, col 2: x skew (off-axis)
        P.m11 = 2f * n / (t - b);        // row 1, col 1: y scale
        P.m12 = (t + b) / (t - b);       // row 1, col 2: y skew (off-axis)
        P.m22 = -(f + n) / (f - n);      // row 2, col 2: depth (A)
        P.m23 = -2f * f * n / (f - n);   // row 2, col 3: depth (B)
        P.m32 = -1f;                     // row 3, col 2: w = -z_c

        //Debug.Log(P.ToString("F5"));

        cam.projectionMatrix = P; // set the camera's projection matrix to the off-axis projection matrix

        

    }

    void OnDisable()
    {
        cam.ResetProjectionMatrix(); // reset the camera's projection matrix to the default when this script is disabled
    }
}
