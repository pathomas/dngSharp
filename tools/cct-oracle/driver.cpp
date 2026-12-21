#include "native_cct.h"
int main() {
    // Forward: kelvin and tint -> xy (native LegacyGetXY).
    const double kelvins[] = {1000, 1200, 1500, 1600, 1667, 2000, 2850, 2856, 3200, 4000, 4150, 5000, 5500, 6500, 7500, 10000, 20000};
    const double tints[] = {-20, 0, 20};
    for (double k : kelvins) for (double t : tints) {
        dng_xy_coord xy = LegacyGetXY(k, t);
        printf("GET %.1f %.1f %.10f %.10f\n", k, t, xy.x, xy.y);
    }
    // Inverse: xy -> kelvin and tint (native LegacySetXY).
    const dng_xy_coord pts[] = {{0.3457,0.3585},{0.3324,0.3474},{0.3127,0.3290},{0.2990,0.3149},{0.4476,0.4074},
        {0.31310,0.33727},{0.34588,0.35875},{0.37417,0.37281},{0.37208,0.37529},{0.40910,0.39430},{0.44018,0.40329},
        {0.348483,0.351747},{0.310061,0.316150},{0.3500,0.3600},{0.2500,0.2500}};
    for (auto p : pts) {
        double T = 0, tint = 0;
        LegacySetXY(p, T, tint);
        printf("SET %.6f %.6f %.6f %.6f\n", p.x, p.y, T, tint);
    }
    return 0;
}
