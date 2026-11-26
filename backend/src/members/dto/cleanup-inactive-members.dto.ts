import { IsInt, IsNumber, IsOptional, Max, Min } from 'class-validator';

export class CleanupInactiveMembersDto {
  @IsOptional()
  @IsInt()
  @Min(1)
  @Max(120)
  inactiveMonths?: number;

  @IsOptional()
  @IsNumber()
  @Min(0)
  maxBalance?: number;

  @IsOptional()
  @IsNumber()
  @Min(0)
  maxTotalTopup?: number;
}
