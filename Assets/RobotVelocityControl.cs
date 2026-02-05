using System;
using UnityEngine;

public class RobotVelocityControl : MonoBehaviour
{
    public float lvx = 0.0f;   // Robot Front Axis Linear velocity in meters
    public float lvy = 0.0f;   // Robot Right Axis Linear velocity in meters
    public float lvz = 0.0f;   // Robot Down Axis Linear velocity in meters
    public float avz = 0.0f;   // Robot Down Axis Angular velocity in radians/second
    public bool movementActive = false;

    public Rigidbody rb;

    void Start()
    {
        this.rb = GetComponent<Rigidbody>();
    }

    private void moveVelocityRigidbody()
    {
        Vector3 movement = new Vector3(lvx * Time.deltaTime, lvz * Time.deltaTime, lvy * Time.deltaTime);
        transform.Translate(movement);
        transform.Rotate(0, avz * Time.deltaTime, 0);
    }

    public void moveVelocity(float _lvx, float _lvy, float _lvz, float _avz)
    {
        this.lvx = _lvx;
        this.lvy = _lvy;
        this.lvz = _lvz;
        this.avz = _avz;
        this.movementActive = true;
    }

    void FixedUpdate()
    {
        if (movementActive)
        {
            moveVelocityRigidbody();
        }
    }
}
