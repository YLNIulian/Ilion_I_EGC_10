#version 330 core

// Tema 8, varianta A: piateta noaptea. Lumina se calculeaza pe FRAGMENT (Phong / Blinn-Phong, tasta B),
// in WORLD SPACE, pentru trei feluri de surse:
//   luna      = lumina DIRECTIONALA: aceeasi directie peste tot, fara atenuare;
//   felinare  = lumini PUNCTIFORME cu atenuare; pozitiile si intensitatile vin ca TABLOURI de uniforme;
//   lanterna  = lumina SPOT legata de camera: doar in interiorul unui con, cu marginea neteda.
// Varful este phong.vert (pozitia si normala in world space, normala cu uNormalMatrix).

in vec3 vWorldPos;
in vec3 vNormal;
in vec3 vBase;

uniform vec3 uViewPos;
uniform bool uBlinn;

// Lumina ambientala (cerul noptii), deja inmultita cu intensitatea.
uniform vec3 uAmbient;

// Luna: uMoonDir = directia in care MERGE lumina (de la luna spre scena).
uniform vec3 uMoonDir;
uniform vec3 uMoonColor;

// Felinarele.
#define LAMPS 4
uniform vec3 uLampPos[LAMPS];
uniform float uLampPower[LAMPS];
uniform vec3 uLampColor;
uniform vec3 uLampAtt;          // (kc, kl, kq)

// Lanterna.
uniform vec3 uSpotPos;
uniform vec3 uSpotDir;
uniform vec3 uSpotColor;        // culoarea x intensitatea
uniform float uSpotAngle;       // grade: jumatatea deschiderii conului (unghiul exterior)
uniform float uSpotSoftness;    // 0..1: cat din con este margine estompata

// Materialul.
uniform float uKd;
uniform float uKs;
uniform float uShininess;
uniform float uEmission;        // ferestrele luminate: lumina proprie, independenta de surse

out vec4 FragColor;

// Difuza + speculara pentru o singura sursa: L = directia spre sursa, light = culoarea x intensitatea
// (cu atenuarea / conul deja aplicate).
vec3 shade(vec3 N, vec3 V, vec3 L, vec3 light)
{
    float diffuse = max(dot(N, L), 0.0);
    float specular = 0.0;
    if (diffuse > 0.0)
    {
        if (uBlinn)
        {
            vec3 H = normalize(L + V);
            specular = pow(max(dot(N, H), 0.0), 4.0 * uShininess);
        }
        else
        {
            vec3 R = reflect(-L, N);
            specular = pow(max(dot(R, V), 0.0), uShininess);
        }
    }
    // reflexia are culoarea luminii (plastic, piatra uda), difuza culoarea obiectului
    return (uKd * diffuse * vBase + uKs * specular) * light;
}

float attenuation(float d, vec3 k)
{
    return 1.0 / (k.x + k.y * d + k.z * d * d);
}

void main()
{
    vec3 N = normalize(vNormal);
    vec3 V = normalize(uViewPos - vWorldPos);

    vec3 color = uAmbient * vBase;

    // 1. Luna (directionala): L = -directia razelor, aceeasi in orice punct.
    color += shade(N, V, normalize(-uMoonDir), uMoonColor);

    // 2. Felinarele (punctiforme, cu atenuare).
    for (int i = 0; i < LAMPS; i++)
    {
        vec3 toLamp = uLampPos[i] - vWorldPos;
        float d = length(toLamp);
        color += shade(N, V, toLamp / d, uLampColor * uLampPower[i] * attenuation(d, uLampAtt));
    }

    // 3. Lanterna (spot): punctiforma, dar numai in interiorul conului.
    vec3 toSpot = uSpotPos - vWorldPos;
    float ds = length(toSpot);
    vec3 Ls = toSpot / ds;
    float cosTheta = dot(-Ls, normalize(uSpotDir));               // unghiul fata de axa conului
    float cosOuter = cos(radians(uSpotAngle));
    float cosInner = cos(radians(uSpotAngle * (1.0 - uSpotSoftness)));
    float cone = smoothstep(cosOuter, cosInner, cosTheta);         // 0 in afara, 1 in interior
    color += shade(N, V, Ls, uSpotColor * cone * attenuation(ds, vec3(1.0, 0.03, 0.01)));

    // 4. Emisia (ferestre): se adauga indiferent de lumini.
    color += uEmission * vBase;

    FragColor = vec4(color, 1.0);
}
