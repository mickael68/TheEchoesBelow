using UnityEngine;
using TMPro;

/// <summary>
/// Fait réagir la réceptionniste quand le joueur approche :
/// - elle se tourne vers lui (corps) et le regarde (tête, via IK si Humanoid)
/// - elle joue une animation de salut (paramètre Trigger optionnel)
/// - elle joue un son et affiche une réplique (optionnels)
/// À placer sur le GameObject racine du personnage (celui qui porte l'Animator).
/// </summary>
[RequireComponent(typeof(Animator))]
public class ReceptionistReaction : MonoBehaviour
{
    [Header("Détection du joueur")]
    [Tooltip("Laisser vide : le script cherchera l'objet tagué \"Player\".")]
    public Transform player;
    [Tooltip("Distance à laquelle elle remarque le joueur (mètres).")]
    public float detectionRadius = 4f;
    [Tooltip("Distance à laquelle elle l'oublie (un peu plus grande pour éviter le clignotement).")]
    public float loseRadius = 5f;
    [Tooltip("Écart de hauteur maximal (m) : ignore le joueur aux autres étages.")]
    public float maxHeightGap = 1.5f;
    [Tooltip("Optionnel : si coché, elle ne réagit que si elle peut voir le joueur (pas de mur entre eux).")]
    public bool requireLineOfSight = false;
    public LayerMask obstacleMask = ~0;

    [Header("Rotation du corps")]
    [Tooltip("Vitesse de rotation (degrés/seconde).")]
    public float turnSpeed = 180f;
    [Tooltip("Revient à son orientation d'origine quand le joueur part.")]
    public bool returnToIdleRotation = true;

    [Header("Regard (Humanoid + 'IK Pass' coché sur le layer de l'Animator)")]
    public bool useHeadLook = true;
    [Range(0f, 1f)] public float lookWeight = 0.8f;
    [Range(0f, 1f)] public float bodyLookWeight = 0.2f;
    public float eyeHeight = 1.6f;
    public float lookBlendSpeed = 3f;

    [Header("Animation de salut (optionnel)")]
    [Tooltip("Nom d'un paramètre Trigger dans l'Animator, ex : \"Greet\". Laisser vide pour ignorer.")]
    public string greetTrigger = "Greet";
    [Tooltip("Nom d'un paramètre Bool dans l'Animator, vrai tant que le joueur est proche, ex : \"PlayerNear\".")]
    public string playerNearBool = "PlayerNear";

    [Header("Son et réplique (optionnels)")]
    public AudioSource audioSource;
    public AudioClip greetingClip;
    public TMP_Text dialogueText;
    [TextArea] public string greetingLine = "Bonjour ! Bienvenue à l'accueil.";
    public float dialogueDuration = 3f;

    [Header("Anti-spam")]
    [Tooltip("Temps minimum entre deux salutations (secondes).")]
    public float greetCooldown = 10f;

    Animator animator;
    Quaternion idleRotation;
    bool playerNear;
    float lastGreetTime = -999f;
    float currentLookWeight;
    float hideDialogueAt = -1f;
    int greetHash, nearHash;
    bool hasGreetParam, hasNearParam;

    void Awake()
    {
        animator = GetComponent<Animator>();
        idleRotation = transform.rotation;

        if (player == null)
        {
            GameObject p = GameObject.FindGameObjectWithTag("Player");
            if (p != null) player = p.transform;
            else Debug.LogWarning($"[{name}] Aucun objet tagué \"Player\" trouvé : assigne le joueur dans l'Inspector.", this);
        }

        // On vérifie que les paramètres existent, pour éviter les erreurs dans la console.
        greetHash = Animator.StringToHash(greetTrigger);
        nearHash = Animator.StringToHash(playerNearBool);
        foreach (AnimatorControllerParameter param in animator.parameters)
        {
            if (param.nameHash == greetHash && param.type == AnimatorControllerParameterType.Trigger) hasGreetParam = true;
            if (param.nameHash == nearHash && param.type == AnimatorControllerParameterType.Bool) hasNearParam = true;
        }

        if (dialogueText != null) dialogueText.gameObject.SetActive(false);
    }

    void Update()
    {
        if (player == null) return;

        float distance = FlatDistance(transform.position, player.position);
        if (Mathf.Abs(player.position.y - transform.position.y) > maxHeightGap) distance = float.MaxValue;
        // Absente (la nuit, DayPresence coupe l'Animator) : pas de réaction
        if (!animator.enabled) distance = float.MaxValue;

        // Hystérésis : entre detectionRadius et loseRadius, on garde l'état actuel.
        if (!playerNear && distance <= detectionRadius && CanSeePlayer())
            OnPlayerArrive();
        else if (playerNear && distance > loseRadius)
            OnPlayerLeave();

        UpdateBodyRotation();

        float targetWeight = (playerNear && useHeadLook) ? lookWeight : 0f;
        currentLookWeight = Mathf.MoveTowards(currentLookWeight, targetWeight, lookBlendSpeed * Time.deltaTime);

        if (hideDialogueAt > 0f && Time.time >= hideDialogueAt)
        {
            if (dialogueText != null) dialogueText.gameObject.SetActive(false);
            hideDialogueAt = -1f;
        }
    }

    void OnPlayerArrive()
    {
        playerNear = true;
        if (hasNearParam) animator.SetBool(nearHash, true);

        if (Time.time - lastGreetTime < greetCooldown) return;
        lastGreetTime = Time.time;

        if (hasGreetParam) animator.SetTrigger(greetHash);
        if (audioSource != null && greetingClip != null) audioSource.PlayOneShot(greetingClip);
        if (dialogueText != null && !string.IsNullOrEmpty(greetingLine))
        {
            dialogueText.text = greetingLine;
            dialogueText.gameObject.SetActive(true);
            hideDialogueAt = Time.time + dialogueDuration;
        }
        else if (!string.IsNullOrEmpty(greetingLine)) HudMessage.Show(greetingLine, dialogueDuration);
    }

    void OnPlayerLeave()
    {
        playerNear = false;
        if (hasNearParam) animator.SetBool(nearHash, false);
    }

    void UpdateBodyRotation()
    {
        Quaternion target;
        if (playerNear)
        {
            Vector3 dir = player.position - transform.position;
            dir.y = 0f; // seulement l'axe vertical : elle ne se penche pas
            if (dir.sqrMagnitude < 0.0001f) return;
            target = Quaternion.LookRotation(dir);
        }
        else if (returnToIdleRotation)
        {
            target = idleRotation;
        }
        else return;

        transform.rotation = Quaternion.RotateTowards(transform.rotation, target, turnSpeed * Time.deltaTime);
    }

    // Appelé par Unity uniquement si l'Animator est Humanoid et que "IK Pass" est coché sur le layer.
    void OnAnimatorIK(int layerIndex)
    {
        if (player == null) return;
        animator.SetLookAtWeight(currentLookWeight, bodyLookWeight, 1f, 1f, 0.5f);
        animator.SetLookAtPosition(player.position + Vector3.up * eyeHeight);
    }

    bool CanSeePlayer()
    {
        if (!requireLineOfSight) return true;
        Vector3 from = transform.position + Vector3.up * eyeHeight;
        Vector3 to = player.position + Vector3.up * eyeHeight;
        if (Physics.Linecast(from, to, out RaycastHit hit, obstacleMask, QueryTriggerInteraction.Ignore))
            return hit.transform == player || hit.transform.IsChildOf(player);
        return true;
    }

    static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f; b.y = 0f;
        return Vector3.Distance(a, b);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(transform.position, detectionRadius);
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, loseRadius);
    }
}
