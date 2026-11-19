import { IsDateString, IsIn, IsOptional, IsString, IsUUID } from 'class-validator';

export class QuerySessionsDto {
  @IsOptional()
  @IsUUID()
  pcId?: string;

  @IsOptional()
  @IsDateString()
  from?: string;

  @IsOptional()
  @IsDateString()
  to?: string;

  @IsOptional()
  @IsDateString()
  endedFrom?: string;

  @IsOptional()
  @IsDateString()
  endedTo?: string;

  @IsOptional()
  @IsIn(['ACTIVE', 'CLOSED'])
  status?: 'ACTIVE' | 'CLOSED';

  @IsOptional()
  @IsString()
  limit?: string;
}
