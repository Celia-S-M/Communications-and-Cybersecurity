using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class MoveSphereScript : MonoBehaviour
{
    private Rigidbody sphereRigidbody;
    public float speed = 5f;

    void Start()
    {
        sphereRigidbody = GetComponent<Rigidbody>();
    }

    void FixedUpdate()
    {
        Vector3 direction = Vector3.zero;

        if (Input.GetKey(KeyCode.W))
            direction += transform.forward;

        if (Input.GetKey(KeyCode.S))
            direction -= transform.forward;

        if (Input.GetKey(KeyCode.A))
            direction -= transform.right;

        if (Input.GetKey(KeyCode.D))
            direction += transform.right;

        if (direction != Vector3.zero)
        {
            direction.Normalize();
            sphereRigidbody.MovePosition(
                sphereRigidbody.position + direction * speed * Time.fixedDeltaTime
            );
        }
    }
}
