/* SPDX-License-Identifier: GPL-2.0+ */
/* Research only: compiled for ROCK Pi S, not a Polaris board image. */
#include <asm/arch-rockchip/grf_rk3308.h>
#include <stddef.h>

_Static_assert(offsetof(struct rk3308_grf, os_reg2) == 0x508, "GRF OS_REG2 offset");
_Static_assert(offsetof(struct rk3308_grf, os_reg3) == 0x50c, "GRF OS_REG3 offset");

noinline void polaris_preboot_report(void)
{
	const struct rk3308_grf *grf = (const void *)0xff000000UL;
	u32 r2, r3, again2, again3;
	ulong el, daif, sctlr = 0, freq;
	/* Only two documented GRF registers; no arbitrary address input. */
	r2 = readl(&grf->os_reg2);
	r3 = readl(&grf->os_reg3);
	again2 = readl(&grf->os_reg2);
	again3 = readl(&grf->os_reg3);
	asm volatile("mrs %0, CurrentEL" : "=r"(el));
	asm volatile("mrs %0, DAIF" : "=r"(daif));
	asm volatile("mrs %0, CNTFRQ_EL0" : "=r"(freq));
	el = (el >> 2) & 3;
	switch (el) {
	case 3: asm volatile("mrs %0, SCTLR_EL3" : "=r"(sctlr)); break;
	case 2: asm volatile("mrs %0, SCTLR_EL2" : "=r"(sctlr)); break;
	case 1: asm volatile("mrs %0, SCTLR_EL1" : "=r"(sctlr)); break;
	default: hang();
	}
	printf("POLARIS_PREBOOT_V1 r2=%08x r3=%08x repeat=%u el=%lu daif=%lx sctlr=%lx cntfrq=%lu base=%lx bytes=%lx top=%lx\n",
	       r2, r3, (unsigned int)(r2 == again2 && r3 == again3),
	       el, daif, sctlr, freq, (ulong)gd->ram_base,
	       (ulong)gd->ram_size, (ulong)gd->ram_top);
	/* Encode the same snapshot used by the future read-only EP0 transport. */
	struct polaris_preboot_snapshot snapshot = {
		r2, r3, (unsigned int)(r2 == again2 && r3 == again3),
		(unsigned int)el, daif, sctlr, freq, gd->ram_base,
		gd->ram_size, gd->ram_top
	};
	unsigned char report[POLARIS_PREBOOT_BYTES];
	polaris_preboot_encode(report, &snapshot);
	printf("POLARIS_PREBOOT_BIN_V1 ");
	for (unsigned int i = 0; i < sizeof(report); i++)
		printf("%02x", (unsigned int)report[i]);
	puts("\n");
	puts("POLARIS_PREBOOT_HALT_V1\n");
	hang();
}
